using System.Diagnostics;
using Microsoft.Extensions.Logging;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;

namespace HydrateEpisodePodcastProjections;

/// <summary>
/// One-off (#1477): find episodes whose denormalised podcast projection lags the live podcast and optionally
/// hydrate them with <see cref="Episode.SetPodcastProperties"/>. Default is dry-run.
/// </summary>
public class HydrateEpisodePodcastProjectionsProcessor(
    IPodcastRepository podcastRepository,
    IEpisodeRepository episodeRepository,
    ILogger<HydrateEpisodePodcastProjectionsProcessor> logger)
{
    private static int _lastProgressLength;
    private long _lastProgressWriteTicks;
    private const int ProgressIntervalMs = 150;

    public async Task<int> Run(HydrateEpisodePodcastProjectionsRequest request)
    {
        var podcasts = await LoadPodcasts(request.PodcastId);
        var totalPodcasts = podcasts.Count;
        logger.LogInformation(
            "Scanning {PodcastCount} podcast(s). Dry-run={DryRun}. SampleLimit={SampleLimit}.",
            totalPodcasts, !request.Apply, request.SampleLimit);

        var totalEpisodesScanned = 0;
        var laggingCount = 0;
        var nameLagCount = 0;
        var termsLagCount = 0;
        var removedLagCount = 0;
        var savedCount = 0;
        var samples = new List<LagSample>();
        var podcastsCompleted = 0;
        var stopwatch = Stopwatch.StartNew();

        foreach (var podcast in podcasts)
        {
            var currentPodcast = podcastsCompleted + 1;
            await foreach (var episode in episodeRepository.GetByPodcastId(podcast.Id))
            {
                totalEpisodesScanned++;
                var mismatch = EpisodePodcastProjectionHydration.Describe(podcast, episode);
                if (!mismatch.Any)
                {
                    MaybeWriteProgress(
                        stopwatch.Elapsed, currentPodcast, totalPodcasts, totalEpisodesScanned, laggingCount,
                        request.Apply);
                    continue;
                }

                laggingCount++;
                if (mismatch.PodcastName)
                {
                    nameLagCount++;
                }

                if (mismatch.PublisherSearchTerms)
                {
                    termsLagCount++;
                }

                if (mismatch.ParentRemoved)
                {
                    removedLagCount++;
                }

                if (request.SampleLimit == 0 || samples.Count < request.SampleLimit)
                {
                    samples.Add(new LagSample(
                        episode.Id,
                        podcast.Id,
                        mismatch.PodcastName,
                        mismatch.PublisherSearchTerms,
                        mismatch.ParentRemoved,
                        episode.PodcastName,
                        podcast.Name.Trim()));
                }

                if (request.Apply)
                {
                    var (updated, _) = episode.SetPodcastProperties(podcast);
                    if (updated)
                    {
                        await episodeRepository.Save(episode);
                        savedCount++;
                    }
                }

                MaybeWriteProgress(
                    stopwatch.Elapsed, currentPodcast, totalPodcasts, totalEpisodesScanned,
                    request.Apply ? savedCount : laggingCount, request.Apply);
            }

            podcastsCompleted++;
            WriteProgress(
                stopwatch.Elapsed, podcastsCompleted, totalPodcasts, totalEpisodesScanned,
                request.Apply ? savedCount : laggingCount, request.Apply, force: true);
        }

        ClearProgressLine();

        logger.LogInformation("Dry-run mode: {DryRun}", !request.Apply);
        logger.LogInformation("Podcasts scanned: {PodcastCount}", totalPodcasts);
        logger.LogInformation("Episodes scanned: {EpisodeCount}", totalEpisodesScanned);
        logger.LogInformation("Episodes with lagging podcast projection: {LaggingCount}", laggingCount);
        logger.LogInformation("  podcastName mismatches: {Count}", nameLagCount);
        logger.LogInformation("  publisherSearchTerms mismatches: {Count}", termsLagCount);
        logger.LogInformation("  parentRemoved mismatches: {Count}", removedLagCount);

        foreach (var sample in samples)
        {
            logger.LogInformation(
                "Sample episode {EpisodeId} (podcast {PodcastId}): name={NameLag} terms={TermsLag} removed={RemovedLag}; " +
                "episodePodcastName='{EpisodeName}' livePodcastName='{LiveName}'.",
                sample.EpisodeId, sample.PodcastId, sample.PodcastName, sample.PublisherSearchTerms,
                sample.ParentRemoved, sample.EpisodePodcastName, sample.LivePodcastName);
        }

        if (request.Apply)
        {
            logger.LogInformation("Episodes saved after SetPodcastProperties: {SavedCount}", savedCount);
        }
        else if (laggingCount > 0)
        {
            logger.LogInformation(
                "Dry-run only. Re-run with --apply to hydrate {LaggingCount} episode(s) (needs explicit production approval).",
                laggingCount);
        }

        return 0;
    }

    private async Task<List<Podcast>> LoadPodcasts(Guid? podcastId)
    {
        if (podcastId is null)
        {
            return await podcastRepository.GetAll().ToListAsync();
        }

        var podcast = await podcastRepository.GetPodcast(podcastId.Value);
        if (podcast is null)
        {
            throw new InvalidOperationException($"Podcast '{podcastId}' was not found.");
        }

        return [podcast];
    }

    private void MaybeWriteProgress(
        TimeSpan elapsed,
        int currentPodcast,
        int totalPodcasts,
        int episodesScanned,
        int episodeCount,
        bool apply,
        bool force = false)
    {
        WriteProgress(elapsed, currentPodcast, totalPodcasts, episodesScanned, episodeCount, apply, force);
    }

    private void WriteProgress(
        TimeSpan elapsed,
        int currentPodcast,
        int totalPodcasts,
        int episodesScanned,
        int episodeCount,
        bool apply,
        bool force = false)
    {
        var now = Environment.TickCount64;
        if (!force && now - _lastProgressWriteTicks < ProgressIntervalMs)
        {
            return;
        }

        _lastProgressWriteTicks = now;

        var podcastsStarted = Math.Max(currentPodcast, 1);
        var estimatedTotalEpisodes = podcastsStarted > 0
            ? (long)Math.Round(episodesScanned * (double)totalPodcasts / podcastsStarted)
            : episodesScanned;
        estimatedTotalEpisodes = Math.Max(estimatedTotalEpisodes, episodesScanned);

        var percent = estimatedTotalEpisodes > 0
            ? Math.Min(99.9, 100d * episodesScanned / estimatedTotalEpisodes)
            : 100d * currentPodcast / Math.Max(totalPodcasts, 1);

        var episodesPerSecond = episodesScanned / Math.Max(elapsed.TotalSeconds, 0.001);
        var remainingEpisodes = Math.Max(0, estimatedTotalEpisodes - episodesScanned);
        var eta = episodesPerSecond > 0
            ? TimeSpan.FromSeconds(remainingEpisodes / episodesPerSecond)
            : TimeSpan.Zero;

        var episodeLabel = apply ? "saved" : "lagging";
        var message =
            $"  Podcast {currentPodcast:N0}/{totalPodcasts:N0} | episodes {episodesScanned:N0}/{estimatedTotalEpisodes:N0} ({percent:F1}%) | {episodesPerSecond:F1} ep/s | elapsed {FormatDuration(elapsed)} | ETA {FormatDuration(eta)} | {episodeLabel}: {episodeCount:N0}";
        var padding = Math.Max(0, _lastProgressLength - message.Length);
        Console.Write($"\r{message}{new string(' ', padding)}");
        _lastProgressLength = message.Length;
        Console.Out.Flush();
    }

    private static void ClearProgressLine()
    {
        if (_lastProgressLength <= 0)
        {
            return;
        }

        Console.Write($"\r{new string(' ', _lastProgressLength)}\r");
        _lastProgressLength = 0;
        Console.Out.Flush();
    }

    private static string FormatDuration(TimeSpan duration)
    {
        if (duration.TotalHours >= 1)
        {
            return $"{(int)duration.TotalHours}h {duration.Minutes:D2}m";
        }

        if (duration.TotalMinutes >= 1)
        {
            return $"{(int)duration.TotalMinutes}m {duration.Seconds:D2}s";
        }

        return $"{duration.Seconds}s";
    }

    private sealed record LagSample(
        Guid EpisodeId,
        Guid PodcastId,
        bool PodcastName,
        bool PublisherSearchTerms,
        bool ParentRemoved,
        string? EpisodePodcastName,
        string LivePodcastName);
}
