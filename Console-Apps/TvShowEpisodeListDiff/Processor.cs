using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using RedditPodcastPoster.Catalogue.TvShows;
using RedditPodcastPoster.Models.TvShows;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;

namespace TvShowEpisodeListDiff;

/// <summary>Read-only dry run (RPP #1673 slice a): it reads shows and TheTVDB and prints reports. It writes nothing.</summary>
public class Processor(
    ITvShowRepository tvShowRepository,
    ITvShowEpisodeListDiff diff,
    ILogger<Processor> logger)
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    /// <summary>The <c>--json</c> document: enums as strings so it survives enum reordering and reads plainly.</summary>
    public static string ToJson(IReadOnlyList<TvShowEpisodeListDiffReport> reports) =>
        JsonSerializer.Serialize(reports, JsonOptions);

    public async Task<int> Process(TvShowEpisodeListDiffRequest request, CancellationToken cancellationToken)
    {
        var shows = new List<TvShow>();
        if (request.All)
        {
            await foreach (var show in tvShowRepository.GetAll().WithCancellation(cancellationToken))
            {
                if (show.Removed != true && show.TvdbId is not null)
                {
                    shows.Add(show);
                }
            }
        }
        else
        {
            foreach (var id in request.TvShowIds.Distinct())
            {
                var show = await tvShowRepository.GetTvShow(id);
                if (show is null)
                {
                    logger.LogError("TV show '{id}' was not found.", id);
                    return 1;
                }

                shows.Add(show);
            }
        }

        if (shows.Count == 0)
        {
            logger.LogError("Provide --tv-show-id or --all.");
            return 1;
        }

        var options = new TvShowEpisodeListDiffOptions { IncludeSpecials = request.IncludeSpecials };
        var reports = new List<TvShowEpisodeListDiffReport>();
        foreach (var show in shows)
        {
            reports.Add(await diff.DiffAsync(show, options, cancellationToken));
        }

        if (request.Json)
        {
            Console.WriteLine(ToJson(reports));
        }
        else
        {
            reports.ForEach(Print);
        }

        return reports.Any(r => r.Status == TvShowEpisodeListDiffStatus.UpstreamFailed) ? 2 : 0;
    }

    private static void Print(TvShowEpisodeListDiffReport report)
    {
        Console.WriteLine(
            $"{report.TvShowName} ({report.TvShowId}) tvdb={report.TvdbSeriesId} status={report.Status}" +
            (report.Error is null ? "" : $" error={report.Error}"));
        if (report.Status == TvShowEpisodeListDiffStatus.UpstreamEmpty)
        {
            Console.WriteLine($"  WARNING: TheTVDB listed no episodes (stored={report.StoredCount}); nothing can be concluded.");
        }

        if (!report.IsComplete)
        {
            return;
        }

        Console.WriteLine(
            $"  stored={report.StoredCount} listed={report.UpstreamCount} matched={report.Matched.Count} " +
            $"missing={report.Missing.Count} notYetAired={report.NotYetAiredCount} undated={report.UndatedCount} " +
            $"specialsSkipped={report.SpecialsSkippedCount} alreadyStaged={report.AlreadyStagedCount}");
        foreach (var m in report.Missing)
        {
            Console.WriteLine(
                $"  MISSING S{m.SeasonNumber:00}E{m.EpisodeNumber:00} {m.AirDate:yyyy-MM-dd} tvdb={m.TvdbEpisodeId} " +
                $"{m.Title}{(m.IsSpecial ? " [special]" : "")}");
        }
    }
}
