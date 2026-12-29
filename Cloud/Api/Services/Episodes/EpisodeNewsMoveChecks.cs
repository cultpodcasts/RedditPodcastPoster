using Api.Models;
using Api.Services.Catalogue;
using Microsoft.Extensions.Logging;
using RedditPodcastPoster.CloudflareRedirect.Models;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.News;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.UrlSubmission.Services;

namespace Api.Services.Episodes;

/// <summary>Which requested episodes a move to news would write, and which ids refuse the whole request.</summary>
public record EpisodeNewsMovePlan(
    IReadOnlyList<Episode> ToMove,
    IReadOnlyList<Guid> AlreadyMoved,
    IReadOnlyList<Guid> NotFound,
    IReadOnlyList<Guid> Conflicts)
{
    public string? Refusal => NotFound.Count > 0
        ? "Some episode ids are not episodes of this podcast. Nothing was moved"
        : Conflicts.Count > 0
            ? "Some episode ids are already a TV episode, a film or a news report of another organisation. Nothing was moved"
            : null;
}

/// <summary>
/// The read-only checks of "Move to news", shared by the write route (<see cref="EpisodeNewsMoveService"/>) and its
/// look-only preview route (cultpodcasts/Api#501, Api#412 D2), so a preview refuses what the write would refuse.
/// Nothing here writes.
/// </summary>
public static class EpisodeNewsMoveChecks
{
    /// <summary>Ids per Cosmos <c>IN</c> lookup when checking for existing playables with the same id.</summary>
    public const int LookupChunkSize = 100;

    public static EpisodeNewsMoveResult PodcastNotFound() => NotFound("Podcast not found");

    public static EpisodeNewsMoveResult BadRequest(string error) =>
        new(EpisodeNewsMoveStatus.BadRequest, Error: error);

    private static EpisodeNewsMoveResult NotFound(string error) =>
        new(EpisodeNewsMoveStatus.NotFound, Error: error);

    public static EpisodeNewsMoveResult? Validate(EpisodeNewsMoveRequest request)
    {
        var hasId = request.NewsOrganisationId is { } id && id != Guid.Empty;
        var hasName = !string.IsNullOrWhiteSpace(request.NewsOrganisationName);
        if (hasId == hasName)
        {
            return BadRequest("Give exactly one of newsOrganisationId or newsOrganisationName");
        }

        if (request.CreateOrganisation && !hasName)
        {
            return BadRequest("createOrganisation needs newsOrganisationName");
        }

        if (!string.IsNullOrWhiteSpace(request.Publisher) && !request.CreateOrganisation)
        {
            return BadRequest(
                "publisher only applies to a new news organisation (createOrganisation). Edit the organisation to change its publisher");
        }

        if (hasName && request.NewsOrganisationName!.Contains('/'))
        {
            return BadRequest("News organisation name cannot contain '/'");
        }

        return null;
    }

    /// <summary>
    /// The existing target organisation, or a refusal. Both null: no organisation has the name and the request asks for
    /// one to be created, which is allowed. A name is matched among news organisations only.
    /// </summary>
    public static async Task<(NewsOrganisation? Existing, EpisodeNewsMoveResult? Stop)> MatchOrganisation(
        EpisodeNewsMoveRequest request,
        INewsOrganisationRepository newsOrganisationRepository,
        ICatalogueNameRedirectGuard nameRedirectGuard,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        if (request.NewsOrganisationId is { } id && id != Guid.Empty)
        {
            var byId = await newsOrganisationRepository.GetNewsOrganisation(id);
            if (byId is null)
            {
                return (null, NotFound("News organisation not found"));
            }

            return byId.Removed == true
                ? (null, BadRequest("A removed news organisation cannot take reports"))
                : (byId, null);
        }

        var name = request.NewsOrganisationName!.Trim();
        var matches = await PublisherNameAttachLookup.FindByName(newsOrganisationRepository, name, cancellationToken);
        if (matches.Count > 1)
        {
            logger.LogError("{method}: {count} news organisations are named '{name}'.",
                nameof(MatchOrganisation), matches.Count, name);
            return (null, new EpisodeNewsMoveResult(
                EpisodeNewsMoveStatus.Conflict,
                Error: "Several news organisations have this name. Pick the organisation by id"));
        }

        if (matches.Count == 1)
        {
            var match = matches[0];
            if (request.CreateOrganisation)
            {
                logger.LogInformation(
                    "{method}: News organisation '{name}' already exists ('{organisationId}'); the episodes join it and the publisher is not applied.",
                    nameof(MatchOrganisation), match.Name, match.Id);
            }

            return match.Removed == true
                ? (null, BadRequest("A removed news organisation cannot take reports"))
                : (match, null);
        }

        if (!request.CreateOrganisation)
        {
            return (null, NotFound("No news organisation has this name"));
        }

        // Only a name no organisation holds reaches here (an existing one joined above, so a resume is unaffected).
        // A name that is a live news/{name} redirect source would send the new organisation's URLs elsewhere (#1787):
        // refuse before a file key is allocated or anything is saved.
        var redirectCheck = await nameRedirectGuard.Check(CatalogueRedirectKind.NewsOrganisation, name);
        if (!redirectCheck.IsClear)
        {
            return (null, new EpisodeNewsMoveResult(
                EpisodeNewsMoveStatus.Conflict,
                Error: redirectCheck.Message)
            {
                Retryable = redirectCheck.Outcome == CatalogueNameRedirectOutcome.Unavailable,
                RedirectKey = redirectCheck.RedirectKey,
                RedirectTarget = redirectCheck.RedirectTarget
            });
        }

        return (null, null);
    }

    /// <summary>
    /// Classifies every requested id. <paramref name="organisationId"/> is null when the organisation does not exist
    /// yet, so no news report can already be in it.
    /// </summary>
    public static async Task<EpisodeNewsMovePlan> Plan(
        Guid podcastId,
        IReadOnlyList<Guid> episodeIds,
        Guid? organisationId,
        IEpisodeRepository episodeRepository,
        INewsReportRepository newsReportRepository,
        ITvShowEpisodeRepository tvShowEpisodeRepository,
        IFilmRepository filmRepository,
        CancellationToken cancellationToken)
    {
        var requested = episodeIds.ToHashSet();
        var episodes = (await ReadEpisodes(episodeRepository, podcastId, requested, cancellationToken))
            .ToDictionary(episode => episode.Id);
        var reports = new Dictionary<Guid, NewsReport>();
        var otherPlayables = new HashSet<Guid>();
        foreach (var chunk in episodeIds.Chunk(LookupChunkSize))
        {
            var ids = chunk.ToList();
            await foreach (var report in newsReportRepository.GetAllBy(item => ids.Contains(item.Id))
                               .WithCancellation(cancellationToken))
            {
                reports[report.Id] = report;
            }

            await foreach (var tvEpisode in tvShowEpisodeRepository.GetAllBy(item => ids.Contains(item.Id))
                               .WithCancellation(cancellationToken))
            {
                otherPlayables.Add(tvEpisode.Id);
            }

            await foreach (var film in filmRepository.GetAllBy(item => ids.Contains(item.Id))
                               .WithCancellation(cancellationToken))
            {
                otherPlayables.Add(film.Id);
            }
        }

        var toMove = new List<Episode>();
        var alreadyMoved = new List<Guid>();
        var notFound = new List<Guid>();
        var conflicts = new List<Guid>();
        foreach (var id in episodeIds)
        {
            var inTarget = reports.TryGetValue(id, out var report) && report.NewsOrganisationId == organisationId;
            if (otherPlayables.Contains(id) || (report is not null && !inTarget))
            {
                conflicts.Add(id);
            }
            else if (episodes.TryGetValue(id, out var episode))
            {
                toMove.Add(episode);
            }
            else if (inTarget)
            {
                alreadyMoved.Add(id);
            }
            else
            {
                notFound.Add(id);
            }
        }

        return new EpisodeNewsMovePlan(toMove, alreadyMoved, notFound, conflicts);
    }

    /// <summary>
    /// Reads only the requested episodes, with a single-partition <c>IN</c> query per <see cref="LookupChunkSize"/>
    /// ids, so no route scans the podcast's whole back catalogue.
    /// </summary>
    public static async Task<List<Episode>> ReadEpisodes(
        IEpisodeRepository episodeRepository,
        Guid podcastId,
        IEnumerable<Guid> ids,
        CancellationToken cancellationToken)
    {
        var episodes = new List<Episode>();
        foreach (var chunk in ids.Distinct().Chunk(LookupChunkSize))
        {
            var chunkIds = chunk.ToList();
            await foreach (var episode in episodeRepository
                               .GetByPodcastId(podcastId, item => chunkIds.Contains(item.Id))
                               .WithCancellation(cancellationToken))
            {
                episodes.Add(episode);
            }
        }

        return episodes;
    }
}
