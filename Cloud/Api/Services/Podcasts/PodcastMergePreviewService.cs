using System.Globalization;
using System.Text.Json;
using Api.Dtos;
using Api.Models;
using Microsoft.Extensions.Logging;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.Models.Serialization;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.PodcastServices.Abstractions.Matching;

namespace Api.Services.Podcasts;

/// <summary>
/// The dry run of merging one podcast into another (#2036, first slice of #1921). A query: it reads both podcasts and
/// their episodes and writes nothing. Matching is <see cref="IEpisodeMerger.FindMatch"/>, the indexer's own.
/// </summary>
public class PodcastMergePreviewService(
    IPodcastRepository podcastRepository,
    IEpisodeRepository episodeRepository,
    IEpisodeMerger episodeMerger,
    ILogger<PodcastMergePreviewService> logger) : IPodcastMergePreviewService
{
    public async Task<PodcastMergePreviewResult> PreviewAsync(
        Guid targetId, Guid sourceId, CancellationToken cancellationToken)
    {
        try
        {
            if (targetId == sourceId)
            {
                return new PodcastMergePreviewResult(
                    PodcastMergePreviewStatus.BadRequest, Error: "A podcast cannot be merged into itself");
            }

            var target = await podcastRepository.GetPodcast(targetId);
            var source = await podcastRepository.GetPodcast(sourceId);
            if (target is null || source is null)
            {
                return new PodcastMergePreviewResult(PodcastMergePreviewStatus.NotFound, Error: "Podcast not found");
            }

            if (target.IsRemoved() || source.IsRemoved())
            {
                return new PodcastMergePreviewResult(
                    PodcastMergePreviewStatus.BadRequest, Error: "A removed podcast cannot be merged");
            }

            var targetEpisodes = await episodeRepository.GetByPodcastId(targetId).ToListAsync(cancellationToken);
            var sourceEpisodes = await episodeRepository.GetByPodcastId(sourceId).ToListAsync(cancellationToken);

            var rows = sourceEpisodes
                .OrderByDescending(x => x.ReleaseUtc)
                .ThenBy(x => x.Id)
                .Select(x => Plan(target, x, targetEpisodes))
                .ToList();
            // A conflicting row claims its target too, so the episode that could merge is not reported as clean.
            var claimedTwice = rows
                .Where(x => x.TargetEpisodeId is not null)
                .GroupBy(x => x.TargetEpisodeId)
                .Where(x => x.Count() > 1)
                .Select(x => x.Key)
                .ToHashSet();

            return new PodcastMergePreviewResult(PodcastMergePreviewStatus.Ok, new PodcastMergePreviewResponse
            {
                TargetPodcastId = target.Id,
                TargetPodcastName = target.Name,
                SourcePodcastId = source.Id,
                SourcePodcastName = source.Name,
                Episodes = rows
                    .Select(x => x.Action == PodcastMergeActionDto.Merge && claimedTwice.Contains(x.TargetEpisodeId)
                        ? With(x, PodcastMergeActionDto.Conflict, PodcastMergeReasonDto.SameTargetAsAnother)
                        : x)
                    .ToArray(),
                Differences = Differences(source, target)
            });
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failure to preview merging podcast '{sourceId}' into '{targetId}'.", sourceId,
                targetId);
            return new PodcastMergePreviewResult(PodcastMergePreviewStatus.Failed);
        }
    }

    private PodcastMergePreviewEpisodeDto Plan(Podcast target, Episode episode, IReadOnlyList<Episode> targetEpisodes)
    {
        if (episode.Removed)
        {
            return Row(episode, PodcastMergeActionDto.LeftBehind, PodcastMergeReasonDto.Removed);
        }

        if (episode.IsHeldForApproval())
        {
            return Row(episode, PodcastMergeActionDto.LeftBehind, PodcastMergeReasonDto.HeldForApproval);
        }

        // An earlier merge or move that stopped after saving under the target: finishing it is a move, not a merge
        // of the episode into itself.
        if (targetEpisodes.Any(x => x.Id == episode.Id))
        {
            return Row(episode, PodcastMergeActionDto.Move, null);
        }

        var lookup = episodeMerger.FindMatch(target, episode, targetEpisodes);
        if (lookup.Ambiguous)
        {
            return Row(episode, PodcastMergeActionDto.Conflict, PodcastMergeReasonDto.SeveralMatches);
        }

        if (lookup.Match is not { } match)
        {
            var reversed = ReverseMatches(target, episode, targetEpisodes);
            if (reversed.Count > 1)
            {
                return Row(episode, PodcastMergeActionDto.Conflict, PodcastMergeReasonDto.SeveralMatches);
            }

            return reversed.Count == 1
                ? Matched(episode, reversed[0])
                : PlanUnmatched(target, episode, targetEpisodes);
        }

        return Matched(episode, match);
    }

    /// <summary>
    /// Some of the indexer's rules match one way round only (a late YouTube upload matches stored audio, not the
    /// reverse), so ask again with each target episode as the incoming one.
    /// </summary>
    private List<Episode> ReverseMatches(Podcast target, Episode episode, IReadOnlyList<Episode> targetEpisodes) =>
        targetEpisodes.Where(x => episodeMerger.FindMatch(target, x, [episode]).Match is not null).ToList();

    private static PodcastMergePreviewEpisodeDto Matched(Episode episode, Episode match)
    {
        var reason = Refusal(episode, match);
        return Row(
            episode,
            reason is null ? PodcastMergeActionDto.Merge : PodcastMergeActionDto.Conflict,
            reason,
            match);
    }

    /// <summary>
    /// The indexer's matcher never matches two episodes whose platform ids differ, so the same episode held under
    /// two ids would look like a plain move. Look again without the source's platform identity, and report a
    /// conflict when the look-alike differs by id (or is otherwise not mergeable).
    /// </summary>
    private PodcastMergePreviewEpisodeDto PlanUnmatched(
        Podcast target, Episode episode, IReadOnlyList<Episode> targetEpisodes)
    {
        var lookAlike = episodeMerger.FindMatch(target, WithoutPlatformIdentity(episode), targetEpisodes);
        if (lookAlike.Ambiguous)
        {
            return Row(episode, PodcastMergeActionDto.Conflict, PodcastMergeReasonDto.SeveralMatches);
        }

        return lookAlike.Match is { } twin && Refusal(episode, twin) is { } reason
            ? Row(episode, PodcastMergeActionDto.Conflict, reason, twin)
            : Row(episode, PodcastMergeActionDto.Move, null);
    }

    /// <summary>A detached copy holding only what the episode says about itself, not where it is published.</summary>
    private static Episode WithoutPlatformIdentity(Episode episode)
    {
        var copy = JsonSerializer.Deserialize<Episode>(JsonSerializer.Serialize(episode))!;
        copy.Ids = null;
        copy.Services?.Remove(ServiceKeys.Spotify);
        copy.Services?.Remove(ServiceKeys.Apple);
        copy.Services?.Remove(ServiceKeys.YouTube);
        return copy;
    }

    private static PodcastMergeReasonDto? Refusal(Episode source, Episode match)
    {
        if (match.Removed)
        {
            return PodcastMergeReasonDto.TargetRemoved;
        }

        if (match.IsHeldForApproval())
        {
            return PodcastMergeReasonDto.TargetHeldForApproval;
        }

        if (Differ(EpisodeServicePresence.SpotifyEpisodeId(source), EpisodeServicePresence.SpotifyEpisodeId(match)))
        {
            return PodcastMergeReasonDto.DifferentSpotifyId;
        }

        if (Differ(
                EpisodeServicePresence.AppleEpisodeId(source)?.ToString(CultureInfo.InvariantCulture),
                EpisodeServicePresence.AppleEpisodeId(match)?.ToString(CultureInfo.InvariantCulture)))
        {
            return PodcastMergeReasonDto.DifferentAppleId;
        }

        return Differ(EpisodeServicePresence.YouTubeEpisodeId(source), EpisodeServicePresence.YouTubeEpisodeId(match))
            ? PodcastMergeReasonDto.DifferentYouTubeId
            : null;
    }

    private static bool Differ(string? source, string? match) =>
        !string.IsNullOrWhiteSpace(source) && !string.IsNullOrWhiteSpace(match) &&
        !string.Equals(source, match, StringComparison.Ordinal);

    private static PodcastMergePreviewEpisodeDto Row(
        Episode episode, PodcastMergeActionDto action, PodcastMergeReasonDto? reason, Episode? match = null) =>
        new()
        {
            EpisodeId = episode.Id,
            Title = episode.Title,
            Release = UtcDateTimes.ToUtcOffset(episode.ReleaseUtc),
            Action = action,
            Reason = reason,
            TargetEpisodeId = match?.Id,
            TargetTitle = match?.Title,
            HasPostState = PostStateCarry.HasPostState(episode)
        };

    private static PodcastMergePreviewEpisodeDto With(
        PodcastMergePreviewEpisodeDto row, PodcastMergeActionDto action, PodcastMergeReasonDto reason) =>
        new()
        {
            EpisodeId = row.EpisodeId,
            Title = row.Title,
            Release = row.Release,
            Action = action,
            Reason = reason,
            TargetEpisodeId = row.TargetEpisodeId,
            TargetTitle = row.TargetTitle,
            HasPostState = row.HasPostState
        };

    private static IReadOnlyList<PodcastMergeDifferenceDto> Differences(Podcast source, Podcast target)
    {
        (string Field, Func<Podcast, object?> Value)[] settings =
        [
            ("name", x => x.Name),
            ("publisher", x => x.PublisherName),
            ("language", x => x.Language),
            ("titleRegex", x => x.TitleRegex),
            ("descriptionRegex", x => x.DescriptionRegex),
            ("episodeMatchRegex", x => x.EpisodeMatchRegex),
            ("episodeIncludeTitleRegex", x => x.EpisodeIncludeTitleRegex),
            ("spotifyId", x => x.SpotifyId),
            ("appleId", x => x.AppleId),
            ("youTubeChannelId", x => x.YouTubeChannelId),
            ("youTubePlaylistId", x => x.YouTubePlaylistId),
            ("additionalYouTubeChannelIds", x => string.Join(",", x.AdditionalYouTubeChannelIdList())),
            ("releaseAuthority", x => x.ReleaseAuthority),
            ("primaryPostService", x => x.PrimaryPostService),
            ("indexAllEpisodes", x => x.IndexAllEpisodes),
            ("bypassShortEpisodeChecking", x => x.BypassShortEpisodeChecking),
            ("minimumDuration", x => x.MinimumDuration),
            ("twitterHandle", x => x.TwitterHandle),
            ("blueskyHandle", x => x.BlueskyHandle),
            ("hashTag", x => x.HashTag),
            ("defaultSubject", x => x.DefaultSubject),
            ("youTubePublicationOffset", x => x.YouTubePublicationOffset),
            ("youTubePlaylistOrder", x => x.YouTubePlaylistOrder),
            ("additionalYouTubePlaylists", x => string.Join(",",
                (x.AdditionalYouTubeChannels ?? []).Select(c => $"{c.YouTubeChannelId}:{c.YouTubePlaylistId}"))),
            ("ignoreAllEpisodes", x => x.IgnoreAllEpisodes),
            ("bbcSoundsBrandPid", x => x.BbcSoundsBrandPid),
            ("searchTerms", x => x.SearchTerms),
            ("knownTerms", x => Joined(x.KnownTerms)),
            ("ignoredSubjects", x => Joined(x.IgnoredSubjects)),
            ("ignoredAssociatedSubjects", x => Joined(x.IgnoredAssociatedSubjects)),
            ("enrichmentHashTags", x => Joined(x.EnrichmentHashTags)),
            ("skipEnrichingFromYouTube", x => x.SkipEnrichingFromYouTube),
            ("spotifyMarket", x => x.SpotifyMarket),
            ("carriesFilms", x => x.CarriesFilms),
            ("declinedFilmIds", x => Joined(x.DeclinedFilmIds?.Select(id => id.ToString()))),
            ("alwaysPromoteAsHero", x => x.AlwaysPromoteAsHero),
            ("bundles", x => x.Bundles)
        ];

        return settings
            .Select(x => (x.Field, Source: Text(x.Value(source)), Target: Text(x.Value(target))))
            .Where(x => !string.Equals(x.Source, x.Target, StringComparison.Ordinal))
            .Select(x => new PodcastMergeDifferenceDto { Field = x.Field, Source = x.Source, Target = x.Target })
            .ToArray();
    }

    private static string? Joined(IEnumerable<string>? values) => values is null ? null : string.Join(",", values);

    /// <summary>Unset and empty are the same setting.</summary>
    private static string? Text(object? value)
    {
        var text = Convert.ToString(value, CultureInfo.InvariantCulture);
        return string.IsNullOrEmpty(text) ? null : text;
    }
}
