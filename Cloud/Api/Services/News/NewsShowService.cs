using Api.Models;
using Api.Services.Catalogue;
using Api.Services.Episodes;
using Api.Services.YouTube;
using Microsoft.Extensions.Logging;
using RedditPodcastPoster.CloudflareRedirect.Models;
using RedditPodcastPoster.CloudflareRedirect.Services;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Models.Cosmos;
using RedditPodcastPoster.Models.News;
using RedditPodcastPoster.Persistence.Abstractions.FileKeys;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.PodcastServices.Updaters;
using RedditPodcastPoster.UrlSubmission.Services;

namespace Api.Services.News;

/// <summary>
/// Curator create/get/list/patch for <see cref="NewsShow"/> (#1616 / #1642, cascade #1644). Mirrors
/// <see cref="NewsOrganisationService"/> for lookup (id, or unique case-insensitive name) and PATCH validation
/// (publisher fields, service ids, YouTube playlist guard, channel-wide claim guard for the main and additional
/// channels, and <c>additionalYouTubeChannels</c> via <see cref="AdditionalYouTubeChannelsCore"/>).
/// <list type="bullet">
/// <item>Create takes the owning organisation's parent indexing lease (<see cref="IParentIndexingLockStore"/>, the
/// lease <see cref="NewsOrganisationDeleteService"/> holds while it counts children and deletes), so a show can never be
/// saved under an organisation that is being deleted. While the lease is held create is refused as
/// <see cref="NewsShowCreateStatus.Busy"/> and nothing is written.</item>
/// <item>Patching <c>removed</c>, <c>searchTerms</c> or <c>language</c> cascades the show-to-report projection onto
/// every report carrying this show's id (<see cref="ParentChangeCascade"/>), as organisations do for their reports.</item>
/// <item>Create refuses a name that is a live <c>newsshow/{name}</c> redirect source (#1768), so a renamed show's old URLs
/// cannot be taken by a new show; an unreadable redirect store refuses with a retryable status.</item>
/// </list>
/// </summary>
public class NewsShowService(
    INewsShowRepository newsShowRepository,
    INewsOrganisationRepository newsOrganisationRepository,
    INewsReportRepository newsReportRepository,
    IFileKeyAllocator fileKeyAllocator,
    IServiceIdsUniqueness serviceIdsUniqueness,
    IYouTubePlaylistGuard youTubePlaylistGuard,
    IChannelWideYouTubeClaimGuard channelWideYouTubeClaimGuard,
    EpisodeSearchIndexCleanup searchIndexCleanup,
    IParentIndexingLockStore indexingLockStore,
    IRedirectService redirectService,
    TimeProvider timeProvider,
    ILogger<NewsShowService> logger) : INewsShowService
{
    public const string LockSource = "NewsShowCreate";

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

            // An earlier rename left newsshow/{name} -> {other}: the website would send this show's URLs to the other
            // show. Same read and case rule as the rename loop guard. If the store cannot be read, refuse (like a
            // rename, which fails and changes nothing) rather than create blindly.
            LiveCatalogueRedirect? blockingRedirect;
            try
            {
                blockingRedirect = await redirectService.FindLiveCatalogueRedirect(
                    CatalogueRedirectKind.NewsShow, name);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex,
                    "{method}: Could not read the redirect store to check news show name '{name}'; not created.",
                    nameof(CreateAsync), name);
                return new NewsShowCreateResult(
                    NewsShowCreateStatus.RedirectCheckUnavailable,
                    Error: "The redirect store could not be checked, so the news show was not created. Retry shortly");
            }

            if (blockingRedirect != null)
            {
                logger.LogWarning(
                    "{method}: News show name '{name}' is a live redirect source '{key}' -> '{target}'; not created.",
                    nameof(CreateAsync), name, blockingRedirect.Key, blockingRedirect.Value);
                return new NewsShowCreateResult(
                    NewsShowCreateStatus.RedirectConflict,
                    Error: $"The name '{name}' is a live redirect source ('{blockingRedirect.Key}' -> '{blockingRedirect.Value}'), left by an earlier rename. A show created with it would have its URLs redirected to '{blockingRedirect.Value}'. Choose another name, or remove the stale redirect first",
                    RedirectKey: blockingRedirect.Key,
                    RedirectTarget: blockingRedirect.Value);
            }

            var show = new NewsShow(name)
            {
                NewsOrganisationId = organisation.Id,
                NewsOrganisationName = organisation.Name,
                Description = request.Description?.Trim() ?? string.Empty,
                Language = string.IsNullOrWhiteSpace(request.Language) ? null : request.Language.Trim(),
                SearchTerms = string.IsNullOrWhiteSpace(request.SearchTerms) ? string.Empty : request.SearchTerms.Trim(),
                Removed = request.Removed,
                IndexRemoved = request.IndexRemoved,
                KnownTerms = request.KnownTerms?.ToArray(),
                MigratedFromTvShowId = request.MigratedFromTvShowId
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

            if (ChannelWideYouTubeClaimProjection.ChangeAffectsClaim(request.Change))
            {
                var (projectedChannel, projectedPlaylist, projectedRemoved) =
                    ChannelWideYouTubeClaimProjection.ForParent(
                        show.Indexing, show.IsRemoved(), request.Change);
                if (await channelWideYouTubeClaimGuard.Check(
                        show.Id,
                        ChannelWideYouTubeClaimKind.NewsShow,
                        projectedChannel,
                        projectedPlaylist,
                        projectedRemoved,
                        cancellationToken) is { } claimConflict)
                {
                    logger.LogWarning("{method}: '{id}' refused: {code}. {message}", nameof(UpdateAsync),
                        show.Id, ChannelWideYouTubeClaimConflict.Code, claimConflict.Message);
                    return new NewsShowUpdateResult(
                        NewsShowUpdateStatus.BadRequest,
                        claimConflict.Message,
                        Code: ChannelWideYouTubeClaimConflict.Code);
                }
            }

            if (listRequested || request.Change.Removed != null)
            {
                // An additional channel is claimed channel-wide unless its own playlist scopes it.
                var projectedRemoved = request.Change.Removed ?? show.IsRemoved();
                foreach (var additionalChannel in projectedAdditional)
                {
                    if (await channelWideYouTubeClaimGuard.Check(
                            show.Id,
                            ChannelWideYouTubeClaimKind.NewsShow,
                            additionalChannel.YouTubeChannelId,
                            additionalChannel.YouTubePlaylistId,
                            projectedRemoved,
                            cancellationToken) is { } additionalConflict)
                    {
                        logger.LogWarning("{method}: '{id}' refused: {code}. {message}", nameof(UpdateAsync),
                            show.Id, ChannelWideYouTubeClaimConflict.Code, additionalConflict.Message);
                        return new NewsShowUpdateResult(
                            NewsShowUpdateStatus.BadRequest,
                            additionalConflict.Message,
                            Code: ChannelWideYouTubeClaimConflict.Code);
                    }
                }
            }

            PublisherChangeApplier.Apply(show, request.Change);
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
            if (!request.Change.ChangesChildProjection)
            {
                return new NewsShowUpdateResult(NewsShowUpdateStatus.Accepted);
            }

            // Reports carry the show's search terms, language and removed (publisherSearchTerms / publisherLanguage /
            // parentRemoved), while respecting owning NewsOrganisation.Removed (#1644).
            var organisation = await newsOrganisationRepository.GetNewsOrganisation(show.NewsOrganisationId);
            var cascade = await ParentChangeCascade.Run(
                newsReportRepository.GetByNewsOrganisationId(
                    show.NewsOrganisationId, report => report.NewsShowId == show.Id),
                report => report.SetNewsShowProperties(show, organisation?.Removed).Updated,
                newsReportRepository.Save,
                show.IsRemoved() || organisation?.IsRemoved() == true,
                show.Name,
                searchIndexCleanup,
                logger,
                cancellationToken);

            // The cascade is idempotent: a 500 here tells the curator to retry, which finishes the search clean-up.
            if (!cascade.SearchDeleteSucceeded)
            {
                logger.LogError("{method}: removed '{id}' but deleting its children's search documents failed.",
                    nameof(UpdateAsync), show.Id);
                return new NewsShowUpdateResult(NewsShowUpdateStatus.Failed, "Search clean-up failed; retry the request.");
            }

            return new NewsShowUpdateResult(NewsShowUpdateStatus.Accepted);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "{method}: Failed to update news show '{id}'.", nameof(UpdateAsync),
                request.NewsShowId);
            return new NewsShowUpdateResult(NewsShowUpdateStatus.Failed);
        }
    }

}
