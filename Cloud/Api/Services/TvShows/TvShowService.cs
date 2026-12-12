using Api.Services.YouTube;
using Api.Models;
using Api.Services.Catalogue;
using Api.Services.Episodes;
using Microsoft.Extensions.Logging;
using RedditPodcastPoster.Catalogue.Identity;
using RedditPodcastPoster.EntitySearchIndexer.D1Search;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Models.TvShows;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.UrlSubmission.Services;

namespace Api.Services.TvShows;

public class TvShowService(
    ITvShowRepository tvShowRepository,
    ITvShowEpisodeRepository tvShowEpisodeRepository,
    EpisodeSearchIndexCleanup searchIndexCleanup,
    IServiceIdsUniqueness serviceIdsUniqueness,
    IYouTubePlaylistGuard youTubePlaylistGuard,
    IChannelWideYouTubeClaimGuard channelWideYouTubeClaimGuard,
    IIdentityMetadataEnricher identityMetadata,
    INewsOrganisationRepository newsOrganisationRepository,
    ID1SearchTvShowRepush d1SearchTvShowRepush,
    ILogger<TvShowService> logger) : ITvShowService
{
    public async Task<TvShowListResult> ListByNewsOrganisationAsync(
        Guid newsOrganisationId,
        CancellationToken cancellationToken)
    {
        try
        {
            if (await newsOrganisationRepository.GetNewsOrganisation(newsOrganisationId) is null)
            {
                return new TvShowListResult(TvShowListStatus.OrganisationNotFound);
            }

            var shows = new List<TvShow>();
            await foreach (var show in tvShowRepository
                               .GetAllBy(x => x.NewsOrganisationId == newsOrganisationId)
                               .WithCancellation(cancellationToken))
            {
                shows.Add(show);
            }

            shows.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
            return new TvShowListResult(TvShowListStatus.Found, shows);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "{method}: Failed to list TV shows for news organisation '{orgId}'.",
                nameof(ListByNewsOrganisationAsync), newsOrganisationId);
            return new TvShowListResult(TvShowListStatus.Failed);
        }
    }

    public async Task<TvShowGetResult> GetAsync(string identifier, CancellationToken cancellationToken)
    {
        try
        {
            if (Guid.TryParse(identifier, out var id))
            {
                var byId = await tvShowRepository.GetTvShow(id);
                return byId is null
                    ? new TvShowGetResult(TvShowGetStatus.NotFound)
                    : new TvShowGetResult(TvShowGetStatus.Found, byId);
            }

            var name = PodcastRouteNameNormalizer.Normalize(identifier);
            var matches = await PublisherNameAttachLookup.FindByName(tvShowRepository, name, cancellationToken);
            if (matches.Count == 0)
            {
                return new TvShowGetResult(TvShowGetStatus.NotFound);
            }

            if (matches.Count == 1)
            {
                return new TvShowGetResult(TvShowGetStatus.Found, matches[0]);
            }

            return new TvShowGetResult(
                TvShowGetStatus.Conflict,
                AmbiguousIds: matches.Select(show => show.Id).ToArray());
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "{method}: Failed to get TV show '{identifier}'.", nameof(GetAsync), identifier);
            return new TvShowGetResult(TvShowGetStatus.Failed);
        }
    }

    public async Task<TvShowUpdateResult> UpdateAsync(
        TvShowChangeRequestWrapper request,
        CancellationToken cancellationToken)
    {
        try
        {
            var show = await tvShowRepository.GetTvShow(request.TvShowId);
            if (show is null)
            {
                return new TvShowUpdateResult(TvShowUpdateStatus.NotFound);
            }

            if (!CanonicalIdChangeApplier.TryValidate(
                    request.Change.ImdbId,
                    request.Change.TmdbId,
                    request.Change.TvdbId,
                    out var idError))
            {
                return new TvShowUpdateResult(TvShowUpdateStatus.BadRequest, idError);
            }

            // The belongs-to-news-org facet (#1414): an unknown organisation is a 400 before anything is applied.
            if (request.Change.NewsOrganisationId is { } facetId && facetId != Guid.Empty &&
                await newsOrganisationRepository.GetNewsOrganisation(facetId) is null)
            {
                return new TvShowUpdateResult(
                    TvShowUpdateStatus.BadRequest,
                    $"newsOrganisationId '{facetId}' is not a news organisation.");
            }

            // The keep-list is checked against the stored show before anything is applied, so a 400 or 409 writes nothing.
            // The save loop checks again against the show that wins the ETag race (a trailer attached in the gap).
            if (!TvShowTrailerChangeApplier.TryValidate(show, request.Change.Trailers, out var trailerError))
            {
                return new TvShowUpdateResult(TvShowUpdateStatus.BadRequest, trailerError);
            }

            if (request.Change.Trailers is not null &&
                TvShowTrailerChangeApplier.TrailerIdsTheClientDidNotList(show, request.Change.ExpectedTrailerIds) is
                    { Length: > 0 } unexpectedOnRead)
            {
                return StaleTrailers(show.Id, unexpectedOnRead);
            }

            CanonicalIdChangeApplier.Apply(
                show,
                request.Change.ImdbId,
                request.Change.TmdbId,
                request.Change.TvdbId);
            var previousFacet = show.NewsOrganisationId;
            if (request.Change.NewsOrganisationId is { } newFacet)
            {
                show.NewsOrganisationId = newFacet == Guid.Empty ? null : newFacet;
            }

            var facetChanged = show.NewsOrganisationId != previousFacet;

            var playlistCheck = await youTubePlaylistGuard.Check(
                show.Indexing?.YouTubePlaylistId,
                request.Change.YouTubePlaylistId,
                show.Indexing?.YouTubePlaylistOwnerChannelId,
                cancellationToken);
            if (playlistCheck is { IsAllowed: false } refused)
            {
                logger.LogWarning("{method}: '{id}' refused: {code}. {message}", nameof(UpdateAsync),
                    show.Id, refused.Code, refused.Message);
                return new TvShowUpdateResult(
                    refused.IsRetryable ? TvShowUpdateStatus.ServiceUnavailable : TvShowUpdateStatus.BadRequest,
                    refused.Message,
                    Code: refused.Code);
            }

            if (ChannelWideYouTubeClaimProjection.ChangeAffectsClaim(request.Change))
            {
                var (projectedChannel, projectedPlaylist, projectedRemoved) =
                    ChannelWideYouTubeClaimProjection.ForParent(
                        show.Indexing, show.IsRemoved(), request.Change);
                if (await channelWideYouTubeClaimGuard.Check(
                        show.Id,
                        ChannelWideYouTubeClaimKind.TvShow,
                        projectedChannel,
                        projectedPlaylist,
                        projectedRemoved,
                        cancellationToken) is { } claimConflict)
                {
                    logger.LogWarning("{method}: '{id}' refused: {code}. {message}", nameof(UpdateAsync),
                        show.Id, ChannelWideYouTubeClaimConflict.Code, claimConflict.Message);
                    return new TvShowUpdateResult(
                        TvShowUpdateStatus.BadRequest,
                        claimConflict.Message,
                        Code: ChannelWideYouTubeClaimConflict.Code);
                }
            }

            PublisherChangeApplier.Apply(show, request.Change);
            await TryFillPublisherAsync(show, request.Change, cancellationToken);
            if (await serviceIdsUniqueness.FindConflict(show.Id, request.Change) is { } conflict)
            {
                logger.LogWarning("{method}: {message}", nameof(UpdateAsync), conflict.Message);
                return new TvShowUpdateResult(TvShowUpdateStatus.Conflict, conflict.Message, conflict.OwnerIds);
            }

            show.Indexing = ServiceIdsApplier.Apply(show.Indexing, request.Change, show, logger);
            if (YouTubePlaylistOwnerChannel.DerivedOwnerIfChannelBlank(
                    playlistCheck, show.Indexing?.YouTubeChannelId) is { } derivedOwner)
            {
                // Derive runs after Apply, so request.Change never included this channel for FindConflict.
                // On conflict, skip derive + warn and still save the playlist — playlist-only edits stay
                // allowed; do not refuse the whole PATCH for an automatic channel write.
                if (await serviceIdsUniqueness.FindConflict(
                        show.Id,
                        new TvShowChangeRequest { YouTubeChannelId = derivedOwner }) is { } deriveConflict)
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

            if (await SaveKeepingAttachedTrailers(show, request.Change) is { } notSaved)
            {
                return notSaved;
            }

            if (facetChanged && !show.IsRemoved())
            {
                // #1414: no episode _ts changes, so the D1 drip would never re-send these episodes. Re-push them now.
                // The change is already saved and the push never throws; a batch D1 does not confirm is queued for
                // the retry job (#1709), so the PATCH is 202 either way. A removed show (or one this PATCH removes)
                // is skipped: its episodes are not indexed and the cascade below deletes them. Two concurrent facet
                // PATCHes are last-write-wins in D1 (equal modifiedAt); only a rebuild repairs a mismatch.
                try
                {
                    await d1SearchTvShowRepush.Repush(show, cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    logger.LogWarning("{method}: D1 facet re-push for '{id}' was cancelled; the change is saved.",
                        nameof(UpdateAsync), show.Id);
                }
            }

            if (!request.Change.ChangesChildProjection)
            {
                return new TvShowUpdateResult(TvShowUpdateStatus.Accepted);
            }

            // Same as news: episodes carry the show's search terms, language and removed; removal cascades like a
            // podcast removal (see ParentChangeCascade).
            var cascade = await ParentChangeCascade.Run(
                tvShowEpisodeRepository.GetByTvShowId(show.Id),
                episode => episode.SetTvShowProperties(show).Updated,
                tvShowEpisodeRepository.Save,
                request.Change.Removed == true,
                show.Name,
                searchIndexCleanup,
                logger,
                cancellationToken);

            // The cascade is idempotent: a 500 here tells the curator to retry, which finishes the search clean-up.
            if (!cascade.SearchDeleteSucceeded)
            {
                logger.LogError("{method}: removed '{id}' but deleting its children's search documents failed.",
                    nameof(UpdateAsync), show.Id);
                return new TvShowUpdateResult(TvShowUpdateStatus.Failed, "Search clean-up failed; retry the request.");
            }

            return new TvShowUpdateResult(TvShowUpdateStatus.Accepted);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "{method}: Failed to update TV show '{id}'.", nameof(UpdateAsync), request.TvShowId);
            return new TvShowUpdateResult(TvShowUpdateStatus.Failed);
        }
    }

    private const string StaleTrailersMessage =
        "The TV show's trailers changed after this edit was loaded. Close and reopen the show to edit its trailers.";

    private const int MaxSaveAttempts = 3;

    private TvShowUpdateResult StaleTrailers(Guid tvShowId, Guid[] unexpected)
    {
        logger.LogWarning(
            "{method}: TV show '{tvShowId}' has {count} trailer(s) this edit did not list; not saved.",
            nameof(StaleTrailers), tvShowId, unexpected.Length);
        return new TvShowUpdateResult(
            TvShowUpdateStatus.Conflict,
            StaleTrailersMessage,
            UnexpectedTrailerIds: unexpected);
    }

    /// <summary>
    /// Saves <paramref name="show"/> (the edited copy) with an ETag-guarded replace against the stored show. Attach as
    /// TV show trailer adds trailers to the show document while a curator has it open, and a plain upsert of the
    /// earlier read would drop them. So the trailers (and the Indexer-owned <c>latestReleased</c>) always come from
    /// the show that wins the ETag race:
    /// <list type="bullet">
    /// <item>A trailer keep-list is a 409 when that show holds a trailer id the client did not list, and a 400 when it
    /// no longer holds a listed one; otherwise it is applied to that show's trailers.</item>
    /// <item>Any other edit keeps the trailers already on that show.</item>
    /// </list>
    /// Null on success; otherwise the result to return (nothing saved).
    /// </summary>
    private async Task<TvShowUpdateResult?> SaveKeepingAttachedTrailers(TvShow show, TvShowChangeRequest change)
    {
        for (var attempt = 1; attempt <= MaxSaveAttempts; attempt++)
        {
            var latest = await tvShowRepository.GetTvShowForUpdate(show.Id);
            if (latest is null)
            {
                logger.LogWarning("{method}: TV show '{tvShowId}' was deleted while it was edited.",
                    nameof(SaveKeepingAttachedTrailers), show.Id);
                return new TvShowUpdateResult(TvShowUpdateStatus.NotFound);
            }

            show.Trailers = latest.TvShow.Trailers;
            if (change.Trailers is not null)
            {
                var unexpected = TvShowTrailerChangeApplier.TrailerIdsTheClientDidNotList(
                    latest.TvShow, change.ExpectedTrailerIds);
                if (unexpected.Length > 0)
                {
                    return StaleTrailers(show.Id, unexpected);
                }

                if (!TvShowTrailerChangeApplier.TryValidate(latest.TvShow, change.Trailers, out var error))
                {
                    return new TvShowUpdateResult(TvShowUpdateStatus.BadRequest, error);
                }

                TvShowTrailerChangeApplier.Apply(show, change.Trailers);
            }

            if (latest.TvShow.LatestReleased is { } stored && (show.LatestReleased is not { } edited || stored > edited))
            {
                show.LatestReleased = stored;
            }

            if (await tvShowRepository.TryReplace(show, latest.ETag))
            {
                return null;
            }

            logger.LogWarning(
                "{method}: TV show '{tvShowId}' changed while it was saved (attempt {attempt} of {max}); re-reading.",
                nameof(SaveKeepingAttachedTrailers), show.Id, attempt, MaxSaveAttempts);
        }

        logger.LogError("{method}: TV show '{tvShowId}' kept changing; edit not saved.",
            nameof(SaveKeepingAttachedTrailers), show.Id);
        return new TvShowUpdateResult(TvShowUpdateStatus.Failed);
    }

    /// <summary>
    /// RPP #1436: fill an empty publisher from TMDB (first network, else first production company) when the show has
    /// an IMDb or TMDB id and this PATCH did not set or clear publisher.
    /// </summary>
    private async Task TryFillPublisherAsync(
        RedditPodcastPoster.Models.TvShows.TvShow show,
        TvShowChangeRequest change,
        CancellationToken cancellationToken)
    {
        var skip = new IdentityFieldSkip(
            Publisher: change.PublisherName is not null,
            TmdbId: change.TmdbId is not null);
        if (!IdentityMetadataFill.HasGaps(show, skip))
        {
            return;
        }

        var imdbId = change.ImdbId is null
            ? show.ImdbId
            : change.ImdbId.Trim().Length == 0 ? null : change.ImdbId.Trim();
        var tmdbId = change.TmdbId is null
            ? show.TmdbId
            : change.TmdbId.Value == 0 ? null : change.TmdbId;
        if (imdbId is null && tmdbId is null)
        {
            return;
        }

        var metadata = await identityMetadata.FetchTvShowAsync(tmdbId, imdbId, cancellationToken);
        if (metadata is not null)
        {
            IdentityMetadataFill.Fill(show, metadata, skip);
        }
    }
}
