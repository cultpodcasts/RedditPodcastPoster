using System.Globalization;
using Microsoft.Extensions.Logging;
using RedditPodcastPoster.EpisodeLookup.Existence;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.PodcastServices.YouTube.Quota;
using RedditPodcastPoster.PodcastServices.YouTube.Thumbnails;
using RemovedContentReport.Detection;

namespace RemovedContentReport;

/// <summary>
/// Read-only report of publisher-removed items for one series (#1935): a podcast, TV show, news organisation or news
/// show. It reads the series and its not-removed items, asks YouTube (batched <c>videos.list</c>) and the stored
/// thumbnails what is still there, hands the signals to <see cref="RemovedContentAssessor"/> and prints the verdicts
/// with their evidence. It never saves, patches, deletes or posts anything: the only repository calls are reads.
/// </summary>
public partial class RemovedContentReportProcessor(
    IPodcastRepository podcastRepository,
    IEpisodeRepository episodeRepository,
    ITvShowRepository tvShowRepository,
    ITvShowEpisodeRepository tvShowEpisodeRepository,
    INewsOrganisationRepository newsOrganisationRepository,
    INewsShowRepository newsShowRepository,
    INewsReportRepository newsReportRepository,
    IYouTubeVideoStatusReader youTubeVideoStatusReader,
    IYouTubeThumbnailResolver youTubeThumbnailResolver,
    ICatalogueExistenceCheck existenceCheck,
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

        if (request.SpotCheck)
        {
            return await RunSpotCheck(request, output, cancellationToken);
        }

        var target = await ResolveSeries(request, output, cancellationToken);
        if (target is null)
        {
            return ExitPodcastNotResolved;
        }

        var videoIds = target.Items.SelectMany(x => x.YouTubeIds).ToArray();
        var statuses = await youTubeVideoStatusReader.ReadAsync(videoIds, request.MaxQuotaUnits, cancellationToken);

        var thumbnails = await ProbeThumbnails(target.Items, request, cancellationToken);

        var audio = await CheckAudio(target.Items, request, statuses, cancellationToken);

        var signals = target.Items.Select(item => Signals(item, statuses, thumbnails, audio)).ToArray();

        var series = RemovedContentAssessor.Assess(signals);
        Write(output, target, request, series, statuses, audio);

        logger.LogInformation(
            "RemovedContentReport: {SeriesType} '{SeriesName}' ({SeriesId}): {Total} items; likely-removed {LikelyRemoved}; " +
            "partially-unavailable {Partial}; unknown {Unknown}; purge {Purge}; videos.list calls {Calls}; quota units {Units}. " +
            "Read-only: nothing written.",
            target.Label, target.Name, target.Id, series.Total, series.LikelyRemoved, series.PartiallyUnavailable, series.Unknown,
            series.IsPublisherPurge, statuses.Calls, statuses.QuotaUnits);
        return ExitOk;
    }

    private static EpisodeSignals Signals(
        CheckedItem item,
        YouTubeStatusReadResult statuses,
        IReadOnlyDictionary<Guid, ThumbnailState> thumbnails,
        AudioChecks audio) =>
        new(
            item.Id,
            item.Title,
            item.ReleasedUtc,
            item.YouTubeIds
                .Select(id => statuses.ByVideoId.TryGetValue(id, out var s)
                    ? s
                    : new YouTubeUploadSignal(id, YouTubeUploadState.NotChecked))
                .ToArray(),
            // Held but not asked (no flag, over a cap, or a link with no readable id) is NotChecked.
            audio.Spotify.TryGetValue(item.Id, out var spotify)
                ? spotify
                : item.HoldsSpotify ? ServiceState.NotChecked : ServiceState.NoId,
            audio.Apple.TryGetValue(item.Id, out var apple)
                ? apple
                : item.HoldsApple ? ServiceState.NotChecked : ServiceState.NoId,
            thumbnails[item.Id],
            item.OtherServices);

    private const int ThumbnailProbeParallelism = 4;

    /// <summary>
    /// Probes at most <see cref="RemovedContentReportRequest.MaxThumbnailProbes"/> stored images (newest first),
    /// <see cref="ThumbnailProbeParallelism"/> at a time; the rest are NotChecked. A non-2xx answer (429 and 5xx
    /// included) counts as unusable, a timeout as a failed check: the signal is weak and never decides.
    /// </summary>
    private async Task<Dictionary<Guid, ThumbnailState>> ProbeThumbnails(
        IReadOnlyList<CheckedItem> items, RemovedContentReportRequest request, CancellationToken cancellationToken)
    {
        var states = new Dictionary<Guid, ThumbnailState>();
        var toProbe = new List<(Guid Id, Uri Image)>();
        foreach (var item in items.OrderByDescending(x => x.ReleasedUtc))
        {
            var image = item.Thumbnail;
            if (image is null)
            {
                states[item.Id] = ThumbnailState.NoImage;
            }
            else if (request.SkipThumbnails || toProbe.Count >= request.MaxThumbnailProbes)
            {
                states[item.Id] = ThumbnailState.NotChecked;
            }
            else
            {
                toProbe.Add((item.Id, image));
            }
        }

        using var gate = new SemaphoreSlim(ThumbnailProbeParallelism);
        var results = await Task.WhenAll(toProbe.Select(async probe =>
        {
            await gate.WaitAsync(cancellationToken);
            try
            {
                return (probe.Id, State: await ProbeThumbnail(probe.Image, cancellationToken));
            }
            finally
            {
                gate.Release();
            }
        }));
        foreach (var (id, state) in results)
        {
            states[id] = state;
        }

        return states;
    }

    private async Task<ThumbnailState> ProbeThumbnail(Uri image, CancellationToken cancellationToken)
    {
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
        RemovedContentSeries target,
        RemovedContentReportRequest request,
        SeriesAssessment series,
        YouTubeStatusReadResult statuses,
        AudioChecks audio)
    {
        var inv = CultureInfo.InvariantCulture;
        output.WriteLine("Removed-content report (#1935). READ-ONLY: nothing is written, nothing is removed.");
        output.WriteLine($"{target.Label}: {target.Name} ({target.Id}); {target.RemovedFlag}={target.Removed}");
        output.WriteLine($"Items considered (not already removed): {series.Total}");
        WriteYouTubeAndAudio(output, request, statuses, audio);
        output.WriteLine(
            $"Verdicts: LikelyRemoved {series.LikelyRemoved}; PartiallyUnavailable {series.PartiallyUnavailable}; " +
            $"Available {series.Available}; Unknown {series.Unknown}");
        output.WriteLine(string.Format(
            inv,
            "Series pattern: {0} of {1} conclusive episodes gone from every held service ({2:P0}); YouTube-side unavailable (incl. other services unchecked): {3:P0}; publisher purge: {4}",
            series.LikelyRemoved,
            series.Conclusive,
            series.RemovedShare,
            series.YouTubeGoneShare,
            series.IsPublisherPurge ? "YES" : series.IsInconclusive ? "INCONCLUSIVE (too few conclusive episodes, or more Unknown than conclusive)" : "no"));
        output.WriteLine();

        var listed = series.Episodes
            .Where(a => request.IncludeAll || a.Verdict is RemovalVerdict.LikelyRemoved or RemovalVerdict.PartiallyUnavailable)
            .OrderBy(a => a.Verdict)
            .ThenByDescending(a => a.Confidence)
            .ThenBy(a => a.Signals.ReleasedUtc);
        foreach (var assessment in listed)
        {
            WriteAssessment(output, assessment);
        }

        output.WriteLine();
        output.WriteLine(
            "Nothing was changed. A removal is a curator decision made later through the existing item's route " +
            "(PATCH removed=true); see docs/removed-content-detection.md.");
    }

    private static void WriteYouTubeAndAudio(
        TextWriter output,
        RemovedContentReportRequest request,
        YouTubeStatusReadResult statuses,
        AudioChecks audio)
    {
        output.WriteLine(
            $"YouTube: {statuses.ByVideoId.Count} distinct video ids; {statuses.Calls} videos.list call(s) at up to " +
            $"50 ids each; quota units used {statuses.QuotaUnits} of budget {request.MaxQuotaUnits} " +
            "(1 unit per call; a key's daily limit is 10000)" +
            (statuses.BudgetReached ? "; BUDGET REACHED, remaining videos NotChecked" : string.Empty) +
            (statuses.QuotaExhausted ? "; QUOTA EXHAUSTED, remaining videos Error (Unknown, never removed)" : string.Empty));
        output.WriteLine(
            "Spotify: " + Asked(request.CheckSpotify, audio.SpotifyRequests, request.MaxSpotifyChecks, "--check-spotify",
                audio.SpotifyStopped) +
            "; Apple: " + Asked(request.CheckApple, audio.AppleRequests, request.MaxAppleChecks, "--check-apple",
                audio.AppleStopped) +
            ". An item with a gone YouTube video and an unchecked Spotify, Apple or other service link is " +
            "PartiallyUnavailable, never LikelyRemoved.");

        static string Asked(bool enabled, int requests, int cap, string flag, string? stopped) =>
            enabled
                ? $"{requests} episode request(s) of cap {cap}" +
                  (stopped is null ? string.Empty : $", STOPPED: {stopped}, remaining items not asked")
                : $"not checked (give {flag})";
    }

    private static void WriteAssessment(TextWriter output, EpisodeAssessment assessment)
    {
        output.WriteLine(
            $"[{assessment.Verdict} | confidence {assessment.Confidence}] " +
            $"{assessment.Signals.ReleasedUtc:yyyy-MM-ddTHH:mm:ssZ} {assessment.Signals.Title} ({assessment.Signals.EpisodeId})");
        foreach (var evidence in assessment.Evidence)
        {
            output.WriteLine($"    {evidence.Strength,-6} {evidence.Signal}: {evidence.Detail}");
        }
    }
}
