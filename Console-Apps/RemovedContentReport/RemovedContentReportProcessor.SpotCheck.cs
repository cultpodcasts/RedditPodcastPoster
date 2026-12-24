using Microsoft.Extensions.Logging;
using RedditPodcastPoster.Models.News;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.Models.TvShows;
using RemovedContentReport.Detection;

namespace RemovedContentReport;

/// <summary>
/// Spot check (#1935 section 4): one recent and one older item from each of a random run of live series, so a removal
/// is found without anybody seeing a missing thumbnail. Each item is judged alone: a series pattern means nothing
/// across unrelated series. Reads only.
/// </summary>
public partial class RemovedContentReportProcessor
{
    private async Task<int> RunSpotCheck(
        RemovedContentReportRequest request, TextWriter output, CancellationToken cancellationToken)
    {
        if (request.PodcastId is not null || request.Id is not null ||
            !string.IsNullOrWhiteSpace(request.Podcast) || !string.IsNullOrWhiteSpace(request.Name) ||
            !string.IsNullOrWhiteSpace(request.Type))
        {
            await output.WriteLineAsync(
                "--spot-check samples across series; it takes no --type, --name, --id or --podcast.");
            return ExitPodcastNotResolved;
        }

        if (request.SampleSize < 1 || request.MaxSeries < 1 || request.RecentDays < 1)
        {
            await output.WriteLineAsync("--sample-size, --max-series and --recent-days must each be at least 1.");
            return ExitPodcastNotResolved;
        }

        var seed = request.Seed ?? Random.Shared.Next();
        var sample = await TakeSample(request, new Random(seed), cancellationToken);
        var items = sample.Picks.Select(x => x.Item).ToArray();
        var statuses = await youTubeVideoStatusReader.ReadAsync(
            items.SelectMany(x => x.YouTubeIds).ToArray(), request.MaxQuotaUnits, cancellationToken);
        var thumbnails = await ProbeThumbnails(items, request, cancellationToken);
        var audio = await CheckAudio(items, request, statuses, cancellationToken);
        var assessed = sample.Picks
            .Select(pick => (pick.Series, Assessment: RemovedContentAssessor
                .Assess([Signals(pick.Item, statuses, thumbnails, audio)]).Episodes.Single()))
            .ToArray();

        WriteSpotCheck(output, request, seed, sample.SeriesRead, assessed, statuses, audio);

        var likelyRemoved = 0;
        var partial = 0;
        foreach (var (series, assessment) in assessed)
        {
            if (assessment.Verdict is not (RemovalVerdict.LikelyRemoved or RemovalVerdict.PartiallyUnavailable))
            {
                continue;
            }

            likelyRemoved += assessment.Verdict == RemovalVerdict.LikelyRemoved ? 1 : 0;
            partial += assessment.Verdict == RemovalVerdict.PartiallyUnavailable ? 1 : 0;
            logger.LogWarning(
                "RemovedContentSpotCheck.Candidate type='{SeriesType}' series-id='{SeriesId}' item-id='{ItemId}' " +
                "verdict='{Verdict}' confidence='{Confidence}'",
                series.Type, series.Id, assessment.Signals.EpisodeId, assessment.Verdict, assessment.Confidence);
        }

        logger.LogWarning(
            "RemovedContentSpotCheck.Summary sampled='{Sampled}' series-read='{SeriesRead}' likely-removed='{LikelyRemoved}' " +
            "partially-unavailable='{Partial}' quota-units='{Units}' seed='{Seed}' (read-only)",
            assessed.Length, sample.SeriesRead, likelyRemoved, partial, statuses.QuotaUnits, seed);
        return ExitOk;
    }

    private sealed record SampledSeries(RemovedContentSeriesType Type, Guid Id, string Name);

    private async Task<(IReadOnlyList<(SampledSeries Series, CheckedItem Item)> Picks, int SeriesRead)> TakeSample(
        RemovedContentReportRequest request, Random random, CancellationToken cancellationToken)
    {
        var series = await LiveSeries(cancellationToken);
        // Ordered first, so that one seed gives one sample whatever order Cosmos returns.
        var ordered = series.OrderBy(x => x.Id).ToArray();
        random.Shuffle(ordered);

        var recentWanted = (request.SampleSize + 1) / 2;
        var olderWanted = request.SampleSize - recentWanted;
        var recentSince = DateTime.UtcNow.AddDays(-request.RecentDays);
        var picks = new List<(SampledSeries, CheckedItem)>();
        var read = 0;
        foreach (var candidate in ordered)
        {
            if (read >= request.MaxSeries || (recentWanted == 0 && olderWanted == 0))
            {
                break;
            }

            var items = (await LoadItems(candidate, cancellationToken)).OrderBy(x => x.Id).ToArray();
            read++;
            Pick(items.Where(x => x.ReleasedUtc >= recentSince).ToArray(), ref recentWanted);
            Pick(items.Where(x => x.ReleasedUtc < recentSince).ToArray(), ref olderWanted);

            void Pick(CheckedItem[] bucket, ref int wanted)
            {
                if (wanted == 0 || bucket.Length == 0)
                {
                    return;
                }

                picks.Add((candidate, bucket[random.Next(bucket.Length)]));
                wanted--;
            }
        }

        return (picks, read);
    }

    /// <summary>Every series that is not removed. A news show's reports are read through its organisation.</summary>
    private async Task<IReadOnlyList<SampledSeries>> LiveSeries(CancellationToken cancellationToken)
    {
        var podcasts = await podcastRepository
            .GetAllBy(_ => true, (Podcast x) => new SpotCheckSeriesRef { Id = x.Id, Name = x.Name, Removed = x.Removed })
            .ToListAsync(cancellationToken);
        var shows = await tvShowRepository
            .GetAllBy(_ => true, (TvShow x) => new SpotCheckSeriesRef { Id = x.Id, Name = x.Name, Removed = x.Removed })
            .ToListAsync(cancellationToken);
        var organisations = await newsOrganisationRepository
            .GetAllBy(_ => true,
                (NewsOrganisation x) => new SpotCheckSeriesRef { Id = x.Id, Name = x.Name, Removed = x.Removed })
            .ToListAsync(cancellationToken);

        return Live(RemovedContentSeriesType.Podcast, podcasts)
            .Concat(Live(RemovedContentSeriesType.TvShow, shows))
            .Concat(Live(RemovedContentSeriesType.NewsOrganisation, organisations))
            .ToArray();

        static IEnumerable<SampledSeries> Live(RemovedContentSeriesType type, IEnumerable<SpotCheckSeriesRef> refs) =>
            refs.Where(x => x.Removed != true).Select(x => new SampledSeries(type, x.Id, x.Name));
    }

    private async Task<IReadOnlyList<CheckedItem>> LoadItems(SampledSeries series, CancellationToken cancellationToken)
    {
        switch (series.Type)
        {
            case RemovedContentSeriesType.TvShow:
                var tvEpisodes = await tvShowEpisodeRepository.GetByTvShowId(series.Id).ToListAsync(cancellationToken);
                return tvEpisodes.Where(x => !x.Removed).Select(ToItem).ToArray();

            case RemovedContentSeriesType.NewsOrganisation:
                var reports = await newsReportRepository.GetByNewsOrganisationId(series.Id)
                    .ToListAsync(cancellationToken);
                return reports.Where(x => !x.Removed).Select(ToItem).ToArray();

            default:
                var episodes = await episodeRepository.GetByPodcastId(series.Id, x => !x.Removed)
                    .ToListAsync(cancellationToken);
                return episodes.Select(ToItem).ToArray();
        }
    }

    private static void WriteSpotCheck(
        TextWriter output,
        RemovedContentReportRequest request,
        int seed,
        int seriesRead,
        IReadOnlyList<(SampledSeries Series, EpisodeAssessment Assessment)> assessed,
        YouTubeStatusReadResult statuses,
        AudioChecks audio)
    {
        int Count(RemovalVerdict verdict) => assessed.Count(x => x.Assessment.Verdict == verdict);

        output.WriteLine("Removed-content spot check (#1935). READ-ONLY: nothing is written, nothing is removed.");
        output.WriteLine(
            $"Sampled {assessed.Count} of {request.SampleSize} items from {seriesRead} series read " +
            $"(cap {request.MaxSeries}); recent means the last {request.RecentDays} days; seed {seed}");
        WriteYouTubeAndAudio(output, request, statuses, audio);
        output.WriteLine(
            $"Verdicts: LikelyRemoved {Count(RemovalVerdict.LikelyRemoved)}; " +
            $"PartiallyUnavailable {Count(RemovalVerdict.PartiallyUnavailable)}; " +
            $"Available {Count(RemovalVerdict.Available)}; Unknown {Count(RemovalVerdict.Unknown)}");
        output.WriteLine();

        foreach (var (series, assessment) in assessed
                     .Where(x => request.IncludeAll || x.Assessment.Verdict is RemovalVerdict.LikelyRemoved
                         or RemovalVerdict.PartiallyUnavailable)
                     .OrderBy(x => x.Assessment.Verdict)
                     .ThenByDescending(x => x.Assessment.Confidence))
        {
            WriteAssessment(output, assessment);
            output.WriteLine($"    series: {series.Name} (sweep with --type {CliName(series.Type)} --id {series.Id})");
        }

        output.WriteLine();
        output.WriteLine("Nothing was changed. Sweep the series of a candidate before acting on it.");
    }

    private static string CliName(RemovedContentSeriesType type) => type switch
    {
        RemovedContentSeriesType.TvShow => "tv-show",
        RemovedContentSeriesType.NewsOrganisation => "news-organisation",
        RemovedContentSeriesType.NewsShow => "news-show",
        _ => "podcast"
    };
}
