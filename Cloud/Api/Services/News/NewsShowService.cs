using Api.Models;
using Api.Services.Catalogue;
using Api.Services.YouTube;
using Microsoft.Extensions.Logging;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Models.Cosmos;
using RedditPodcastPoster.Models.News;
using RedditPodcastPoster.Persistence.Abstractions.FileKeys;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.PodcastServices.Updaters;
using RedditPodcastPoster.UrlSubmission.Services;

namespace Api.Services.News;

/// <summary>
/// Curator create/get/list/patch for <see cref="NewsShow"/> (#1616 / #1642). Mirrors <see cref="NewsOrganisationService"/>
/// for lookup (id, or unique case-insensitive name) and PATCH validation (publisher fields, service ids, YouTube playlist
/// guard, and <c>additionalYouTubeChannels</c> via <see cref="AdditionalYouTubeChannelsCore"/>).
/// <list type="bullet">
/// <item>Create takes the owning organisation's parent indexing lease (<see cref="IParentIndexingLockStore"/>, the
/// lease <see cref="NewsOrganisationDeleteService"/> holds while it counts children and deletes), so a show can never be
/// saved under an organisation that is being deleted. While the lease is held create is refused as
/// <see cref="NewsShowCreateStatus.Busy"/> and nothing is written.</item>
/// <item>Patching <c>removed</c>, <c>searchTerms</c> or <c>language</c> is refused (400,
/// <see cref="ReportProjectionDeferredCode"/>) while any report carries this show's id: the show-to-report projection
/// cascade (<c>parentRemoved</c>, <c>publisherSearchTerms</c>, <c>publisherLanguage</c> and search documents, as
/// <see cref="ParentChangeCascade"/> does for organisations) lands with the indexer/cascade slice of #1616, and a silent
/// no-op would leave those reports stale.</item>
/// </list>
/// </summary>
public class NewsShowService(
    INewsShowRepository newsShowRepository,
    INewsOrganisationRepository newsOrganisationRepository,
    INewsReportRepository newsReportRepository,
    IFileKeyAllocator fileKeyAllocator,
    IServiceIdsUniqueness serviceIdsUniqueness,
    IYouTubePlaylistGuard youTubePlaylistGuard,
    IParentIndexingLockStore indexingLockStore,
    TimeProvider timeProvider,
    ILogger<NewsShowService> logger) : INewsShowService
{
    public const string LockSource = "NewsShowCreate";

    /// <summary>Error code when a projection-affecting PATCH is refused because reports already carry the show.</summary>
    public const string ReportProjectionDeferredCode = "news-show-has-reports";

    public async Task<NewsShowCreateResult> CreateAsync(
        NewsShowCreateCommand request,
        CancellationToken cancellationToken)
    {
        try
        {
            if (request is null)
            {
                return new NewsShowCreateResult(NewsShowCreateStatus.BadRequest, Error: "Request body is required");
            }

            var name = request.Name?.Trim() ?? string.Empty;
            if (name.Length == 0)
            {
                return new NewsShowCreateResult(NewsShowCreateStatus.BadRequest, Error: "News show name is required");
            }

            if (name.Contains('/'))
            {
                return new NewsShowCreateResult(NewsShowCreateStatus.BadRequest, Error: "News show name cannot contain '/'");
            }

            if (request.NewsOrganisationId == Guid.Empty)
            {
                return new NewsShowCreateResult(NewsShowCreateStatus.BadRequest, Error: "newsOrganisationId is required");
            }

            // Same lease NewsOrganisationDeleteService takes around its child count + delete: either the delete sees this
            // show (and refuses) or this create sees the organisation gone (404), never an orphaned show.
            await using var lease = await ParentIndexingLease.TryStart(
                indexingLockStore,
                timeProvider,
                request.NewsOrganisationId,
                CatalogueParentsUpdater.IndexingLockStaleAfter,
                NewsReportOrganisationMoveService.LockHeartbeatInterval,
                LockSource,
                logger);
            if (lease is null)
            {
                logger.LogWarning(
                    "{method}: News organisation '{orgId}' is being indexed or deleted; news show '{name}' not created.",
                    nameof(CreateAsync), request.NewsOrganisationId, name);
                return new NewsShowCreateResult(
                    NewsShowCreateStatus.Busy,
                    Error: "The news organisation is being indexed. Retry in a few minutes");
            }

            var organisation = await newsOrganisationRepository.GetNewsOrganisation(request.NewsOrganisationId);
            if (organisation is null)
            {
                return new NewsShowCreateResult(NewsShowCreateStatus.OrganisationNotFound, Error: "News organisation was not found");
            }

            if (organisation.Removed == true)
            {
                return new NewsShowCreateResult(NewsShowCreateStatus.BadRequest, Error: "Cannot create a news show under a removed news organisation");
            }

            var clashes = await PublisherNameAttachLookup.FindByName(newsShowRepository, name, cancellationToken);
            if (clashes.Count > 0)
            {
                var existing = clashes[0];
                logger.LogWarning("{method}: A news show named '{name}' already exists ('{existingId}').",
                    nameof(CreateAsync), name, existing.Id);
                return new NewsShowCreateResult(
                    NewsShowCreateStatus.Conflict,
                    Id: existing.Id,
                    Name: existing.Name,
                    NewsOrganisationId: existing.NewsOrganisationId,
                    NewsOrganisationName: existing.NewsOrganisationName,
                    Error: "A news show with this name already exists");
            }

            var show = new NewsShow(name)
            {
                NewsOrganisationId = organisation.Id,
                NewsOrganisationName = organisation.Name,
                Description = request.Description?.Trim() ?? string.Empty,
                Language = string.IsNullOrWhiteSpace(request.Language) ? null : request.Language.Trim(),
                SearchTerms = string.IsNullOrWhiteSpace(request.SearchTerms) ? string.Empty : request.SearchTerms.Trim()
            };
            if (!string.IsNullOrWhiteSpace(request.Publisher))
            {
                show.PublisherName = request.Publisher.Trim();
            }

            show.FileKey = await fileKeyAllocator.Allocate(FileKeyKind.NewsShow, show.Name, show.Id);
            await newsShowRepository.Save(show);

            logger.LogInformation(
                "{method}: Created news show '{showId}' '{name}' under news organisation '{orgId}' '{orgName}'.",
                nameof(CreateAsync), show.Id, show.Name, organisation.Id, organisation.Name);

            return new NewsShowCreateResult(
                NewsShowCreateStatus.Accepted,
                Id: show.Id,
                Name: show.Name,
                NewsOrganisationId: show.NewsOrganisationId,
                NewsOrganisationName: show.NewsOrganisationName);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "{method}: Failed to create news show '{name}'.", nameof(CreateAsync), request?.Name);
            return new NewsShowCreateResult(NewsShowCreateStatus.Failed);
        }
    }

    public async Task<NewsShowGetResult> GetAsync(string identifier, CancellationToken cancellationToken)
    {
        try
        {
            if (Guid.TryParse(identifier, out var id))
            {
                var byId = await newsShowRepository.GetNewsShow(id);
                return byId is null
                    ? new NewsShowGetResult(NewsShowGetStatus.NotFound)
                    : new NewsShowGetResult(NewsShowGetStatus.Found, byId);
            }

            var name = PodcastRouteNameNormalizer.Normalize(identifier);
            var matches = await PublisherNameAttachLookup.FindByName(newsShowRepository, name, cancellationToken);
            if (matches.Count == 0)
            {
                return new NewsShowGetResult(NewsShowGetStatus.NotFound);
            }

            if (matches.Count == 1)
            {
                return new NewsShowGetResult(NewsShowGetStatus.Found, matches[0]);
            }

            return new NewsShowGetResult(
                NewsShowGetStatus.Conflict,
                AmbiguousIds: matches.Select(show => show.Id).ToArray());
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "{method}: Failed to get news show '{identifier}'.", nameof(GetAsync), identifier);
            return new NewsShowGetResult(NewsShowGetStatus.Failed);
        }
    }

    public async Task<NewsShowListResult> ListByOrganisationAsync(
        Guid newsOrganisationId,
        CancellationToken cancellationToken)
    {
        try
        {
            var organisation = await newsOrganisationRepository.GetNewsOrganisation(newsOrganisationId);
            if (organisation is null)
            {
                return new NewsShowListResult(NewsShowListStatus.OrganisationNotFound);
            }

            var shows = new List<NewsShow>();
            await foreach (var show in newsShowRepository.GetByNewsOrganisationId(newsOrganisationId)
                               .WithCancellation(cancellationToken))
            {
                shows.Add(show);
            }

            shows.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
            return new NewsShowListResult(NewsShowListStatus.Found, shows);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "{method}: Failed to list news shows for organisation '{orgId}'.",
                nameof(ListByOrganisationAsync), newsOrganisationId);
            return new NewsShowListResult(NewsShowListStatus.Failed);
        }
    }

    public async Task<NewsShowUpdateResult> UpdateAsync(
        NewsShowChangeRequestWrapper request,
        CancellationToken cancellationToken)
    {
        try
        {
            var show = await newsShowRepository.GetNewsShow(request.NewsShowId);
            if (show is null)
            {
                return new NewsShowUpdateResult(NewsShowUpdateStatus.NotFound);
            }

            // The show-to-report projection cascade is not implemented yet (see the class doc), so a projection-affecting
            // edit on a show that reports already carry is refused rather than silently ignored.
            if (request.Change.ChangesChildProjection && await HasReports(show, cancellationToken))
            {
                logger.LogWarning(
                    "{method}: '{id}' refused: removed/searchTerms/language cannot change while reports carry this news show.",
                    nameof(UpdateAsync), show.Id);
                return new NewsShowUpdateResult(
                    NewsShowUpdateStatus.BadRequest,
                    "removed, searchTerms and language cannot be changed while news reports are attached to this news show",
                    Code: ReportProjectionDeferredCode);
            }

            var listRequested = AdditionalYouTubeChannelsCore.ListRequested(
                request.Change.AdditionalYouTubeChannels,
                request.Change.AdditionalYouTubeChannelIds);
            var changeAffectsChannels = listRequested || request.Change.YouTubeChannelId != null;
            var mainChannelAfterPatch = request.Change.YouTubeChannelId ?? show.Indexing?.YouTubeChannelId;

            if (AdditionalYouTubeChannelsCore.Check(
                    request.Change.AdditionalYouTubeChannels,
                    request.Change.AdditionalYouTubeChannelIds,
                    changeAffectsChannels,
                    mainChannelAfterPatch,
                    id => show.AdditionalYouTubeChannelFor(id)?.YouTubePlaylistId,
                    show.AdditionalYouTubeChannels) is { } channelsRefused)
            {
                logger.LogWarning("{method}: '{id}' refused: {code}. {message}", nameof(UpdateAsync),
                    show.Id, channelsRefused.Code, channelsRefused.Message);
                return new NewsShowUpdateResult(
                    NewsShowUpdateStatus.BadRequest, channelsRefused.Message, Code: channelsRefused.Code);
            }

            var playlistCheck = await youTubePlaylistGuard.Check(
                show.Indexing?.YouTubePlaylistId,
                request.Change.YouTubePlaylistId,
                show.Indexing?.YouTubePlaylistOwnerChannelId,
                cancellationToken);
            if (playlistCheck is { IsAllowed: false } refused)
            {
                logger.LogWarning("{method}: '{id}' refused: {code}. {message}", nameof(UpdateAsync),
                    show.Id, refused.Code, refused.Message);
                return new NewsShowUpdateResult(
                    refused.IsRetryable ? NewsShowUpdateStatus.ServiceUnavailable : NewsShowUpdateStatus.BadRequest,
                    refused.Message,
                    Code: refused.Code);
            }

            var projectedAdditional = AdditionalYouTubeChannelsCore.Projected(
                request.Change.AdditionalYouTubeChannels,
                request.Change.AdditionalYouTubeChannelIds,
                id => show.AdditionalYouTubeChannelFor(id)?.YouTubePlaylistId,
                show.AdditionalYouTubeChannels);

            if (listRequested && await AdditionalYouTubeChannelsCore.CheckPlaylists(
                    projectedAdditional,
                    id => show.AdditionalYouTubeChannelFor(id)?.YouTubePlaylistId,
                    youTubePlaylistGuard,
                    cancellationToken) is { } additionalPlaylistRefused)
            {
                logger.LogWarning("{method}: '{id}' refused: {code}. {message}", nameof(UpdateAsync),
                    show.Id, additionalPlaylistRefused.Code, additionalPlaylistRefused.Message);
                return new NewsShowUpdateResult(
                    additionalPlaylistRefused.IsRetryable
                        ? NewsShowUpdateStatus.ServiceUnavailable
                        : NewsShowUpdateStatus.BadRequest,
                    additionalPlaylistRefused.Message,
                    Code: additionalPlaylistRefused.Code);
            }

            PublisherChangeApplier.Apply(show, request.Change);
            // Slice 3 owns NewsShow in ServiceIdsUniqueness.FindConflict (the show's additionalYouTubeChannels are not
            // enumerated for ownership/uniqueness yet) and in IChannelWideYouTubeClaimGuard, as NewsOrganisationService
            // has them (#1616: the slice-3 ticket lists both).
            if (await serviceIdsUniqueness.FindConflict(show.Id, request.Change) is { } conflict)
            {
                logger.LogWarning("{method}: {message}", nameof(UpdateAsync), conflict.Message);
                return new NewsShowUpdateResult(NewsShowUpdateStatus.Conflict, conflict.Message, conflict.OwnerIds);
            }

            show.Indexing = ServiceIdsApplier.Apply(show.Indexing, request.Change, show, logger);
            if (listRequested)
            {
                show.AdditionalYouTubeChannels = AdditionalYouTubeChannelsCore.WithPreservedFlags(
                    projectedAdditional,
                    id => show.AdditionalYouTubeChannelFor(id));
            }

            var derivedOwner = YouTubePlaylistOwnerChannel.DerivedOwnerIfChannelBlank(
                playlistCheck, show.Indexing?.YouTubeChannelId);
            if (derivedOwner != null && show.HoldsAdditionalYouTubeChannel(derivedOwner))
            {
                logger.LogWarning(
                    "{method}: not deriving youTubeChannelId for '{id}': main youTubePlaylistId '{playlistId}' belongs to its additional YouTube channel '{channelId}'.",
                    nameof(UpdateAsync), show.Id, show.Indexing?.YouTubePlaylistId, derivedOwner);
            }
            else if (derivedOwner != null)
            {
                if (await serviceIdsUniqueness.FindConflict(
                        show.Id,
                        new NewsShowChangeRequest { YouTubeChannelId = derivedOwner }) is { } deriveConflict)
                {
                    logger.LogWarning(
                        "{method}: skipping derived youTubeChannelId '{channelId}' for '{id}': {message}",
                        nameof(UpdateAsync), derivedOwner, show.Id, deriveConflict.Message);
                }
                else
                {
                    show.Indexing ??= new CatalogueIndexingSource();
                    show.Indexing.YouTubeChannelId = derivedOwner;
                }
            }

            YouTubePlaylistOwnerChannel.PersistFromCheck(
                show.Indexing?.YouTubePlaylistId,
                playlistCheck,
                () =>
                {
                    if (show.Indexing != null)
                    {
                        show.Indexing.YouTubePlaylistOwnerChannelId = null;
                    }
                },
                owner =>
                {
                    show.Indexing ??= new CatalogueIndexingSource();
                    show.Indexing.YouTubePlaylistOwnerChannelId = owner;
                });

            await newsShowRepository.Save(show);
            return new NewsShowUpdateResult(NewsShowUpdateStatus.Accepted);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "{method}: Failed to update news show '{id}'.", nameof(UpdateAsync),
                request.NewsShowId);
            return new NewsShowUpdateResult(NewsShowUpdateStatus.Failed);
        }
    }

    private async Task<bool> HasReports(NewsShow show, CancellationToken cancellationToken) =>
        await newsReportRepository
            .GetByNewsOrganisationId(show.NewsOrganisationId, report => report.NewsShowId == show.Id)
            .AnyAsync(cancellationToken);
}
