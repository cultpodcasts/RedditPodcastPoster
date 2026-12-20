using System.Globalization;
using Microsoft.Extensions.Logging;
using RedditPodcastPoster.Models.Cosmos;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.PodcastServices.YouTube.Quota;
using RedditPodcastPoster.PodcastServices.YouTube.Thumbnails;
using RemovedContentReport.Detection;

namespace RemovedContentReport;

/// <summary>
/// Read-only report of publisher-removed episodes for one podcast (#1935 slice A). It reads the podcast and its
/// not-removed episodes, asks YouTube (batched <c>videos.list</c>) and the stored thumbnails what is still there,
/// hands the signals to <see cref="RemovedContentAssessor"/> and prints the verdicts with their evidence.
/// It never saves, patches, deletes or posts anything: the only repository calls are reads.
/// </summary>
public class RemovedContentReportProcessor(
    IPodcastRepository podcastRepository,
    IEpisodeRepository episodeRepository,
    IYouTubeVideoStatusReader youTubeVideoStatusReader,
    IYouTubeThumbnailResolver youTubeThumbnailResolver,
    ILogger<RemovedContentReportProcessor> logger)
{
    public const int ExitOk = 0;
    public const int ExitPodcastNotResolved = 2;

    public async Task<int> Run(
        RemovedContentReportRequest request,
        TextWriter output,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(output);

        var podcast = await ResolvePodcast(request, output);
        if (podcast is null)
        {
            return ExitPodcastNotResolved;
        }

        var episodes = await episodeRepository.GetByPodcastId(podcast.Id, x => !x.Removed)
            .ToListAsync(cancellationToken);

        var videoIds = episodes.SelectMany(YouTubeIdsOf).ToArray();
        var statuses = await youTubeVideoStatusReader.ReadAsync(videoIds, request.MaxQuotaUnits, cancellationToken);

        var signals = new List<EpisodeSignals>(episodes.Count);
        foreach (var episode in episodes)
        {
            signals.Add(new EpisodeSignals(
                episode.Id,
                episode.Title,
                episode.ReleaseSort,
                YouTubeIdsOf(episode)
                    .Select(id => statuses.ByVideoId.TryGetValue(id, out var s)
                        ? s
                        : new YouTubeUploadSignal(id, YouTubeUploadState.NotChecked))
                    .ToArray(),
                // Spotify and Apple are a documented gap in v1: the EpisodeLookup clearing-house has no
                // side-effect-free existence check (see docs/removed-content-detection.md), so a held id is NotChecked.
                EpisodeServicePresence.SpotifyEpisodeId(episode) is null ? ServiceState.NoId : ServiceState.NotChecked,
                EpisodeServicePresence.AppleEpisodeId(episode) is null ? ServiceState.NoId : ServiceState.NotChecked,
                await ProbeThumbnail(episode, request.SkipThumbnails, cancellationToken)));
        }

        var series = RemovedContentAssessor.Assess(signals);
        Write(output, podcast, request, series, statuses);

        logger.LogInformation(
            "RemovedContentReport: podcast '{PodcastName}' ({PodcastId}): {Total} episodes; likely-removed {LikelyRemoved}; " +
            "partially-unavailable {Partial}; unknown {Unknown}; purge {Purge}; videos.list calls {Calls}; quota units {Units}. " +
            "Read-only: nothing written.",
            podcast.Name, podcast.Id, series.Total, series.LikelyRemoved, series.PartiallyUnavailable, series.Unknown,
            series.IsPublisherPurge, statuses.Calls, statuses.QuotaUnits);
        return ExitOk;
    }

    private async Task<Podcast?> ResolvePodcast(RemovedContentReportRequest request, TextWriter output)
    {
        if (request.PodcastId is { } id)
        {
            var byId = await podcastRepository.GetPodcast(id);
            if (byId is null)
            {
                await output.WriteLineAsync($"No podcast with id {id}.");
            }

            return byId;
        }

        if (string.IsNullOrWhiteSpace(request.Podcast))
        {
            await output.WriteLineAsync("Give --podcast-id or --podcast.");
            return null;
        }

        var name = request.Podcast.Trim();
        var fileKey = FileKeyFactory.GetFileKey(name);
        var matches = await podcastRepository.GetAllBy(x => x.Name == name || x.FileKey == name || x.FileKey == fileKey)
            .ToListAsync();
        if (matches.Count == 1)
        {
            return matches[0];
        }

        await output.WriteLineAsync(matches.Count == 0
            ? $"No podcast named or keyed '{name}'."
            : $"'{name}' matches {matches.Count} podcasts; use --podcast-id: " +
              string.Join(", ", matches.Select(m => $"{m.Name} ({m.Id})")));
        return null;
    }

    private static IEnumerable<string> YouTubeIdsOf(Episode episode)
    {
        var primary = EpisodeServicePresence.YouTubeEpisodeId(episode);
        var ids = new List<string>();
        if (!string.IsNullOrWhiteSpace(primary))
        {
            ids.Add(primary);
        }

        if (episode.AdditionalYouTube is { Count: > 0 })
        {
            ids.AddRange(episode.AdditionalYouTube
                .Select(a => a.YouTubeId)
                .Where(id => !string.IsNullOrWhiteSpace(id) && !string.Equals(id, primary, StringComparison.Ordinal)));
        }

        return ids;
    }

    private async Task<ThumbnailState> ProbeThumbnail(Episode episode, bool skip, CancellationToken cancellationToken)
    {
        var image = EpisodeServicePresence.TryGetImage(episode, ServiceKeys.YouTube);
        if (image is null)
        {
            return ThumbnailState.NoImage;
        }

        if (skip)
        {
            return ThumbnailState.NotChecked;
        }

        try
        {
            return await youTubeThumbnailResolver.IsStoredImageUsableAsync(image, cancellationToken)
                ? ThumbnailState.Usable
                : ThumbnailState.Unusable;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            // A timeout or network failure is never "withdrawn" (the re-check makes the same rule).
            return ThumbnailState.Error;
        }
    }

    private static void Write(
        TextWriter output,
        Podcast podcast,
        RemovedContentReportRequest request,
        SeriesAssessment series,
        YouTubeStatusReadResult statuses)
    {
        var inv = CultureInfo.InvariantCulture;
        output.WriteLine("Removed-content report (#1935 slice A). READ-ONLY: nothing is written, nothing is removed.");
        output.WriteLine($"Podcast: {podcast.Name} ({podcast.Id}); podcast.Removed={podcast.Removed == true}");
        output.WriteLine($"Episodes considered (not already removed): {series.Total}");
        output.WriteLine(
            $"YouTube: {statuses.ByVideoId.Count} distinct video ids; {statuses.Calls} videos.list call(s) at up to " +
            $"50 ids each; quota units used {statuses.QuotaUnits} of budget {request.MaxQuotaUnits} " +
            "(1 unit per call; a key's daily limit is 10000)" +
            (statuses.BudgetReached ? "; BUDGET REACHED, remaining videos NotChecked" : string.Empty) +
            (statuses.QuotaExhausted ? "; QUOTA EXHAUSTED, remaining videos Error (Unknown, never removed)" : string.Empty));
        output.WriteLine(
            "Spotify / Apple: NOT checked in this version (documented gap: the EpisodeLookup clearing-house has no " +
            "side-effect-free existence check). An episode with a Spotify or Apple id and a gone YouTube video is " +
            "PartiallyUnavailable, never LikelyRemoved.");
        output.WriteLine(
            $"Verdicts: LikelyRemoved {series.LikelyRemoved}; PartiallyUnavailable {series.PartiallyUnavailable}; " +
            $"Available {series.Available}; Unknown {series.Unknown}");
        output.WriteLine(string.Format(
            inv,
            "Series pattern: {0} of {1} conclusive episodes unavailable ({2:P0}); publisher purge: {3}",
            series.LikelyRemoved + series.PartiallyUnavailable,
            series.Conclusive,
            series.UnavailableShare,
            series.IsPublisherPurge ? "YES" : series.IsInconclusive ? "INCONCLUSIVE (too few conclusive episodes)" : "no"));
        output.WriteLine();

        var listed = series.Episodes
            .Where(a => request.IncludeAll || a.Verdict is RemovalVerdict.LikelyRemoved or RemovalVerdict.PartiallyUnavailable)
            .OrderBy(a => a.Verdict)
            .ThenByDescending(a => a.Confidence)
            .ThenBy(a => a.Signals.ReleasedUtc);
        foreach (var assessment in listed)
        {
            output.WriteLine(
                $"[{assessment.Verdict} | confidence {assessment.Confidence}] " +
                $"{assessment.Signals.ReleasedUtc:yyyy-MM-ddTHH:mm:ssZ} {assessment.Signals.Title} ({assessment.Signals.EpisodeId})");
            foreach (var evidence in assessment.Evidence)
            {
                output.WriteLine($"    {evidence.Strength,-6} {evidence.Signal}: {evidence.Detail}");
            }
        }

        output.WriteLine();
        output.WriteLine(
            "Nothing was changed. A removal is a curator decision made later through the existing episode route " +
            "(PATCH removed=true); see docs/removed-content-detection.md.");
    }
}
