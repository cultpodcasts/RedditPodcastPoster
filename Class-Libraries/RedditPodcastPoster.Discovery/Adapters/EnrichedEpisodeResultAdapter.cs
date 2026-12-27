using Microsoft.Extensions.Logging;
using RedditPodcastPoster.Discovery.Models;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.Discovery;
using RedditPodcastPoster.People.Enrichers;
using RedditPodcastPoster.Subjects.Extensions;
using RedditPodcastPoster.Subjects.Matching;
using RedditPodcastPoster.Subjects.Models;

namespace RedditPodcastPoster.Discovery.Adapters;

public class EnrichedEpisodeResultAdapter(
    ISubjectMatcher subjectMatcher,
    IEpisodeGuestEnricher guestEnricher,
#pragma warning disable CS9113 // Parameter is unread.
    ILogger<EnrichedEpisodeResultAdapter> logger
#pragma warning restore CS9113 // Parameter is unread.
) : IEnrichedEpisodeResultAdapter
{
    public async Task<DiscoveryResult> ToDiscoveryResult(EnrichedEpisodeResult episode)
    {
        var discoveryResult = new DiscoveryResult
        {
            State = DiscoveryResultState.Unprocessed
        };

        var matchEpisode = new Episode
        {
            Title = episode.EpisodeResult.EpisodeName,
            Description = episode.EpisodeResult.Description
        };

        // A matched podcast's DescriptionRegex trims the promo boilerplate before the description is matched against
        // subjects (the regex is only compiled by DescriptionRegexTokens.Create; no regex / no match / timeout falls
        // back to the full description). The stored description is unchanged. #1831
        var regexPodcast = episode.PodcastResults.FirstOrDefault(x => !string.IsNullOrWhiteSpace(x.DescriptionRegex));
        var options = regexPodcast == null
            ? null
            : new SubjectEnrichmentOptions(
                IgnoredAssociatedSubjects: null,
                IgnoredSubjects: null,
                DefaultSubject: null,
                DescriptionRegex: regexPodcast.DescriptionRegex,
                PodcastName: regexPodcast.PodcastName);
        var subjects = await subjectMatcher.MatchSubjects(matchEpisode, options);

        discoveryResult.Urls.Apple = episode.EpisodeResult.Urls.Apple;
        discoveryResult.Urls.Spotify = episode.EpisodeResult.Urls.Spotify;
        discoveryResult.Urls.YouTube = episode.EpisodeResult.Urls.YouTube;
        discoveryResult.Sources = episode.EpisodeResult.DiscoverServices;
        discoveryResult.EnrichedTimeFromApple = episode.EpisodeResult.EnrichedTimeFromApple;
        discoveryResult.EnrichedUrlFromSpotify = episode.EpisodeResult.EnrichedUrlFromSpotify;
        discoveryResult.EpisodeName = episode.EpisodeResult.EpisodeName;
        discoveryResult.ShowName = episode.EpisodeResult.ShowName;

        var description = episode.EpisodeResult.Description;
        if (!string.IsNullOrWhiteSpace(description))
        {
            discoveryResult.Description = description;
        }

        var showDescription = episode.EpisodeResult.ShowDescription;
        if (!string.IsNullOrWhiteSpace(showDescription))
        {
            discoveryResult.ShowDescription = showDescription;
        }

        discoveryResult.Released = episode.EpisodeResult.Released;
        if (episode.EpisodeResult.Length.HasValue)
        {
            discoveryResult.Length = episode.EpisodeResult.Length;
        }

        var orderedSubjects = subjects
            .OrderByDescending(x => x.MatchResults.Sum(y => y.Matches))
            .ToArray();
        discoveryResult.Subjects = orderedSubjects.Select(x => x.Subject.Name).ToArray();
        discoveryResult.SubjectMatches = orderedSubjects
            .SelectMany(x => x.ToPlayableSubjectMatches())
            .ToList();

        if (episode.EpisodeResult.ViewCount.HasValue || episode.EpisodeResult.MemberCount.HasValue)
        {
            discoveryResult.YouTubeViews = episode.EpisodeResult.ViewCount;
            discoveryResult.YouTubeChannelMembers = episode.EpisodeResult.MemberCount;
        }

        discoveryResult.ContainsSyntheticMedia = episode.EpisodeResult.ContainsSyntheticMedia;
        discoveryResult.ImageUrl = episode.EpisodeResult.ImageUrl;

        await guestEnricher.EnrichGuests(matchEpisode);
        discoveryResult.Guests = matchEpisode.Guests ?? [];

        discoveryResult.MatchingPodcastIds = episode.PodcastResults.Select(x => x.PodcastId).ToArray();
        discoveryResult.YouTubeChannelId = NullIfEmpty(episode.EpisodeResult.PodcastIds.YouTube);
        discoveryResult.SpotifyId = NullIfEmpty(episode.EpisodeResult.PodcastIds.Spotify);
        discoveryResult.AppleId = episode.EpisodeResult.PodcastIds.Apple;
        return discoveryResult;
    }

    private static string? NullIfEmpty(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value;
}
