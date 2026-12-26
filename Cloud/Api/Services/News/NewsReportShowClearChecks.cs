using RedditPodcastPoster.Models.News;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;

namespace Api.Services.News;

/// <summary>Which requested reports a clear would write, and which ids refuse the whole request.</summary>
public record NewsReportShowClearClassification(
    List<NewsReport> ToClear,
    List<Guid> AlreadyCleared,
    List<Guid> NotFound,
    List<Guid> Conflicts)
{
    public bool Refused => NotFound.Count > 0 || Conflicts.Count > 0;

    public string? Refusal => !Refused
        ? null
        : NotFound.Count > 0
            ? "Some report ids are not news reports. Nothing was moved"
            : "Some report ids are a TV episode or a film. Nothing was moved";
}

/// <summary>
/// The read-only checks of clearing news reports' show, shared by the write route
/// (<see cref="NewsReportNewsShowMoveService"/>) and its look-only preview route (cultpodcasts/Api#412 D2), so a
/// preview refuses what the write would refuse. Nothing here writes.
/// </summary>
public static class NewsReportShowClearChecks
{
    private const int LookupChunkSize = 100;

    public static async Task<NewsReportShowClearClassification> Classify(
        IReadOnlyList<Guid> requestedIds,
        INewsReportRepository newsReportRepository,
        ITvShowEpisodeRepository tvShowEpisodeRepository,
        IFilmRepository filmRepository,
        CancellationToken cancellationToken)
    {
        var reports = await FindReports(requestedIds, newsReportRepository, cancellationToken);
        var others = await FindOtherPlayables(
            requestedIds, tvShowEpisodeRepository, filmRepository, cancellationToken);
        var result = new NewsReportShowClearClassification([], [], [], []);
        foreach (var id in requestedIds)
        {
            var copies = reports.GetValueOrDefault(id) ?? [];
            if (others.Contains(id) || copies.Count > 1)
            {
                result.Conflicts.Add(id);
            }
            else if (copies.Count == 0)
            {
                result.NotFound.Add(id);
            }
            else if (copies[0].NewsShowId is null)
            {
                result.AlreadyCleared.Add(id);
            }
            else
            {
                result.ToClear.Add(copies[0]);
            }
        }

        return result;
    }

    /// <summary>The owning organisations of the reports, or the first organisation id that does not exist.</summary>
    public static async Task<(Dictionary<Guid, NewsOrganisation> Organisations, Guid? Missing)> FindOrganisations(
        IReadOnlyList<NewsReport> reports,
        INewsOrganisationRepository newsOrganisationRepository)
    {
        var organisations = new Dictionary<Guid, NewsOrganisation>();
        foreach (var id in reports.Select(report => report.NewsOrganisationId).Distinct())
        {
            var organisation = await newsOrganisationRepository.GetNewsOrganisation(id);
            if (organisation is null)
            {
                return (organisations, id);
            }

            organisations[id] = organisation;
        }

        return (organisations, null);
    }

    public static string MissingOrganisation(Guid organisationId) =>
        $"News organisation '{organisationId}' not found. Nothing was moved";

    public static async Task<Dictionary<Guid, List<NewsReport>>> FindReports(
        IReadOnlyList<Guid> ids,
        INewsReportRepository newsReportRepository,
        CancellationToken cancellationToken)
    {
        var found = new Dictionary<Guid, List<NewsReport>>();
        foreach (var chunk in ids.Chunk(LookupChunkSize))
        {
            var chunkIds = chunk.ToList();
            await foreach (var report in newsReportRepository.GetAllBy(
                               item => chunkIds.Contains(item.Id)).WithCancellation(cancellationToken))
            {
                if (!found.TryGetValue(report.Id, out var copies))
                {
                    found[report.Id] = copies = [];
                }

                copies.Add(report);
            }
        }

        return found;
    }

    /// <summary>The requested ids that are a TV episode or a film.</summary>
    public static async Task<HashSet<Guid>> FindOtherPlayables(
        IReadOnlyList<Guid> ids,
        ITvShowEpisodeRepository tvShowEpisodeRepository,
        IFilmRepository filmRepository,
        CancellationToken cancellationToken)
    {
        var others = new HashSet<Guid>();
        foreach (var chunk in ids.Chunk(LookupChunkSize))
        {
            var chunkIds = chunk.ToList();
            await foreach (var tvEpisode in tvShowEpisodeRepository.GetAllBy(
                               item => chunkIds.Contains(item.Id)).WithCancellation(cancellationToken))
            {
                others.Add(tvEpisode.Id);
            }

            await foreach (var film in filmRepository.GetAllBy(
                               item => chunkIds.Contains(item.Id)).WithCancellation(cancellationToken))
            {
                others.Add(film.Id);
            }
        }

        return others;
    }
}
