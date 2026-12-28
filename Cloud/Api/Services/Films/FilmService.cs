using Api.Models;
using RedditPodcastPoster.Models.Social;
using Api.Services.Catalogue;
using Api.Services.Episodes;
using Microsoft.Extensions.Logging;
using RedditPodcastPoster.Catalogue.Identity;
using RedditPodcastPoster.Models.Films;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.Tmdb.Models;
using RedditPodcastPoster.UrlSubmission.Services;

namespace Api.Services.Films;

public class FilmService(
    IFilmRepository filmRepository,
    CataloguePlayableSearchSync searchSync,
    IPlayableSocialRetraction socialRetraction,
    IIdentityMetadataEnricher identityMetadata,
    IUrlMembershipLookup urlMembershipLookup,
    ILogger<FilmService> logger) : IFilmService
{
    public async Task<FilmGetResult> GetAsync(string identifier, CancellationToken cancellationToken)
    {
        try
        {
            if (Guid.TryParse(identifier, out var id))
            {
                var byId = await filmRepository.GetFilm(id);
                return byId is null
                    ? new FilmGetResult(FilmGetStatus.NotFound)
                    : new FilmGetResult(FilmGetStatus.Found, byId);
            }

            var name = PodcastRouteNameNormalizer.Normalize(identifier);
            var matches = await PublisherNameAttachLookup.FindByName(filmRepository, name, cancellationToken);
            if (matches.Count == 0)
            {
                return new FilmGetResult(FilmGetStatus.NotFound);
            }

            if (matches.Count == 1)
            {
                return new FilmGetResult(FilmGetStatus.Found, matches[0]);
            }

            return new FilmGetResult(
                FilmGetStatus.Conflict,
                AmbiguousIds: matches.Select(film => film.Id).ToArray());
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "{method}: Failed to get film '{identifier}'.", nameof(GetAsync), identifier);
            return new FilmGetResult(FilmGetStatus.Failed);
        }
    }

    public async Task<FilmUpdateResult> UpdateAsync(
        FilmChangeRequestWrapper request,
        CancellationToken cancellationToken)
    {
        try
        {
            var film = await filmRepository.GetFilm(request.FilmId);
            if (film is null)
            {
                return new FilmUpdateResult(FilmUpdateStatus.NotFound);
            }

            if (SocialHandle.ValidateHandles(request.Change.TwitterHandle, request.Change.BlueskyHandle) is { } handleError)
            {
                return new FilmUpdateResult(FilmUpdateStatus.BadRequest, handleError);
            }

            // Projected before the PATCH, so the match uses the release, length and AT URI the post was made with.
            var target = SocialPostRemovalTarget.For(film);
            var hadTrailers = film.Trailers is { Count: > 0 };
            var hadAdditionalYouTube = film.AdditionalYouTube is { Count: > 0 };
            var readTrailerIds = film.Trailers?.Select(trailer => trailer.Id).ToHashSet() ?? [];

            if (!PlayableChangeApplier.TryParseRelease(request.Change.Release, allowYear: true, out _, out var fieldError) ||
                !PlayableChangeApplier.TryParseDuration(request.Change.Duration, out _, out fieldError) ||
                !FilmLinkChangeApplier.TryValidate(film, request.Change, out fieldError))
            {
                return new FilmUpdateResult(FilmUpdateStatus.BadRequest, fieldError);
            }

            var heldYouTube = await YouTubeAlternateOwnership.ConflictMessageIfHeld(
                urlMembershipLookup,
                YouTubeAlternateOwnership.NewFilmAlternateIds(film, request.Change),
                [film.Id],
                cancellationToken);
            if (heldYouTube is not null)
            {
                return new FilmUpdateResult(FilmUpdateStatus.Conflict, heldYouTube);
            }

            // Same decision as PostStatusApplier, without writing the film this request first read.
            // The replace below applies the request onto the film that wins the ETag race.
            var postStatus = new PostStatusChange(
                request.Change.Tweeted == false && request.Change.MarkUnTweeted != true && film.Tweeted,
                PostStatusApplier.RequestsUnBluesky(film, request.Change.BlueskyPosted, request.Change.UnBluesky));

            // A keep-list is rejected before any write when the stored film already has a trailer this client did
            // not list. The save loop checks again, for a trailer attached in the gap after this read.
            if (request.Change.Trailers is not null)
            {
                var stale = await ReadStaleTrailers(film.Id, request.Change.ExpectedTrailerIds);
                if (stale.Status != FilmUpdateStatus.Accepted)
                {
                    return stale;
                }
            }

            if (request.Change.AdditionalYouTube is not null)
            {
                var stale = await ReadStaleYouTubeAlternates(film.Id, request.Change.ExpectedAdditionalYouTubeIds);
                if (stale.Status != FilmUpdateStatus.Accepted)
                {
                    return stale;
                }
            }

            // Read once, outside the save loop. Applied to the film the save re-reads, only where a field is empty
            // and this request did not touch it (a field the curator cleared in this PATCH stays empty).
            var metadata = await ReadIdentityMetadata(film, request.Change, cancellationToken);
            var skip = SkipFrom(request.Change);
            var refillEmptyAlternativeTitles = IdentityIdsChanged(film, request.Change) && request.Change.AlternativeTitles is null;
            var persisted = await SaveKeepingAttachedTrailers(film.Id, request.Change, readTrailerIds, metadata, skip, cancellationToken, refillEmptyAlternativeTitles);
            if (persisted.Result.Status != FilmUpdateStatus.Accepted || persisted.Film is null)
            {
                return persisted.Result;
            }

            // Deletes run only after the replace. A 409 then leaves the live posts in place, and the stored flags
            // still match them. The flags drop on a later re-read, so a rename during the delete is not overwritten.
            var saved = persisted.Film;
            var outcome = new EpisodeUpdateOutcome
            {
                BlueskyPostDeleted = await socialRetraction.RemoveBlueskyPost(postStatus, saved, target)
            };
            outcome.RecordTweet(await socialRetraction.RemoveTweet(postStatus, saved, target));
            outcome.RecordUnchanged(persisted.FieldsUnchanged);
            if (outcome.TweetDeleted == true || outcome.BlueskyPostDeleted == true)
            {
                var cleared = await filmRepository.Update(saved.Id, stored =>
                {
                    if (outcome.TweetDeleted == true)
                    {
                        stored.ClearTweetState();
                    }

                    if (outcome.BlueskyPostDeleted == true)
                    {
                        stored.ClearBlueskyPostState();
                    }

                    return true;
                });
                if (cleared is not null)
                {
                    saved = cleared;
                }
            }

            // As the episode API: removed=true always deletes the search document and the short link (the film
            // indexer never deletes), so a retry finishes the job; any other edit pushes the document now.
            outcome.SearchIndexer = await searchSync.AfterSave(
                saved,
                target.Projection,
                request.Change.Removed == true,
                cancellationToken,
                trailersCleared: hadTrailers && saved.Trailers is not { Count: > 0 },
                youTubeAlternatesCleared: hadAdditionalYouTube && saved.AdditionalYouTube is not { Count: > 0 });

            return new FilmUpdateResult(FilmUpdateStatus.Accepted, Outcome: outcome);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "{method}: Failed to update film '{id}'.", nameof(UpdateAsync), request.FilmId);
            return new FilmUpdateResult(FilmUpdateStatus.Failed);
        }
    }

    public async Task<EpisodeDeleteResult> DeleteAsync(Guid filmId, CancellationToken cancellationToken)
    {
        try
        {
            var film = await filmRepository.GetFilm(filmId);
            if (film is null)
            {
                logger.LogWarning("Delete: missing film '{filmId}'.", filmId);
                return new EpisodeDeleteResult(EpisodeDeleteStatus.NotFound);
            }

            if (film.Tweeted)
            {
                return new EpisodeDeleteResult(
                    EpisodeDeleteStatus.AlreadySocial,
                    Tweeted: true);
            }

            var shortLinkTarget = SocialPostRemovalTarget.For(film).Projection;
            await filmRepository.Delete(film.Id);
            await searchSync.AfterHardDelete(film.Id, film.Name, shortLinkTarget, cancellationToken);

            logger.LogWarning("Delete removed film '{filmId}' ('{name}').", film.Id, film.Name);
            return new EpisodeDeleteResult(EpisodeDeleteStatus.Deleted);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to delete film '{filmId}'.", filmId);
            return new EpisodeDeleteResult(EpisodeDeleteStatus.Failed);
        }
    }

    /// <summary>
    /// RPP #1430: the film's TMDB metadata when this edit leaves it with an IMDb or TMDB id and either changes an id
    /// or leaves a field identity can fill empty (description, release, runtime, image, publisher, alternative titles).
    /// Null otherwise, or when the lookup fails; the edit is saved either way.
    /// </summary>
    private async Task<TmdbMovieMetadata?> ReadIdentityMetadata(
        Film film,
        FilmChangeRequest change,
        CancellationToken cancellationToken)
    {
        var imdbId = change.ImdbId is null
            ? film.ImdbId
            : change.ImdbId.Trim().Length == 0 ? null : change.ImdbId.Trim();
        var tmdbId = change.TmdbId is null
            ? film.TmdbId
            : change.TmdbId.Value == 0 ? null : change.TmdbId;
        if (imdbId is null && tmdbId is null)
        {
            return null;
        }

        var idsChanged = IdentityIdsChanged(film, change);
        if (!idsChanged && !IdentityMetadataFill.HasGaps(film, SkipFrom(change)))
        {
            return null;
        }

        return await identityMetadata.FetchFilmAsync(tmdbId, imdbId, cancellationToken);
    }

    private static IdentityFieldSkip SkipFrom(FilmChangeRequest change) => new(
        Description: change.Description is not null,
        Release: change.Release is not null,
        Length: change.Duration is not null,
        Image: change.Image is not null,
        AlternativeTitles: change.AlternativeTitles is not null,
        Publisher: change.PublisherName is not null,
        TmdbId: change.TmdbId is not null);

    /// <summary>
    /// True when this PATCH sets a different IMDb or TMDB id than the film already has. A [] alternative-titles
    /// list is then fillable, as long as the request does not send alternativeTitles (RPP #1431).
    /// </summary>
    private static bool IdentityIdsChanged(Film film, FilmChangeRequest change)
    {
        var imdbId = change.ImdbId is null
            ? film.ImdbId
            : change.ImdbId.Trim().Length == 0 ? null : change.ImdbId.Trim();
        var tmdbId = change.TmdbId is null
            ? film.TmdbId
            : change.TmdbId.Value == 0 ? null : change.TmdbId;
        return !string.Equals(imdbId, film.ImdbId, StringComparison.Ordinal) || tmdbId != film.TmdbId;
    }

    private const int MaxSaveAttempts = FilmDocumentUpdate.MaxAttempts;

    private const string StaleTrailersMessage =
        "The film's trailers changed after this edit was loaded. Close and reopen the film to edit its trailers.";

    /// <summary>
    /// Null <paramref name="expectedTrailerIds"/> and an empty array both mean the client listed no trailer ids.
    /// </summary>
    private async Task<FilmUpdateResult> ReadStaleTrailers(Guid filmId, Guid[]? expectedTrailerIds)
    {
        var latest = await filmRepository.GetFilmForUpdate(filmId);
        if (latest is null)
        {
            logger.LogWarning(
                "{method}: Film '{filmId}' was deleted during the edit; not saved.",
                nameof(ReadStaleTrailers), filmId);
            return new FilmUpdateResult(FilmUpdateStatus.NotFound);
        }

        var unexpected = TrailerIdsTheClientDidNotList(latest.Film, expectedTrailerIds);
        return unexpected.Length == 0
            ? new FilmUpdateResult(FilmUpdateStatus.Accepted)
            : StaleTrailers(filmId, unexpected);
    }

    private FilmUpdateResult StaleTrailers(Guid filmId, Guid[] unexpected)
    {
        logger.LogWarning(
            "{method}: Film '{filmId}' has {count} trailer(s) this edit did not list; not saved.",
            nameof(StaleTrailers), filmId, unexpected.Length);
        return new FilmUpdateResult(
            FilmUpdateStatus.Conflict,
            StaleTrailersMessage,
            UnexpectedTrailerIds: unexpected);
    }

    private static Guid[] TrailerIdsTheClientDidNotList(Film film, Guid[]? expectedTrailerIds)
    {
        var expected = expectedTrailerIds is null ? [] : expectedTrailerIds.ToHashSet();
        return film.Trailers?
                   .Where(trailer => !expected.Contains(trailer.Id))
                   .Select(trailer => trailer.Id)
                   .ToArray()
               ?? [];
    }

    private const string StaleYouTubeAlternatesMessage =
        "The film's additional YouTube links changed after this edit was loaded. Close and reopen the film to edit them.";

    private async Task<FilmUpdateResult> ReadStaleYouTubeAlternates(Guid filmId, string[]? expectedIds)
    {
        var latest = await filmRepository.GetFilmForUpdate(filmId);
        if (latest is null)
        {
            return new FilmUpdateResult(FilmUpdateStatus.NotFound);
        }

        var expected = expectedIds is null ? new HashSet<string>(StringComparer.Ordinal) : expectedIds.ToHashSet(StringComparer.Ordinal);
        var unexpected = latest.Film.AdditionalYouTube?
            .Select(item => item.YouTubeId)
            .Where(id => !expected.Contains(id))
            .ToArray() ?? [];
        if (unexpected.Length == 0)
        {
            return new FilmUpdateResult(FilmUpdateStatus.Accepted);
        }

        return StaleYouTubeAlternates(filmId, unexpected);
    }

    private FilmUpdateResult StaleYouTubeAlternates(Guid filmId, string[] unexpected)
    {
        logger.LogWarning(
            "{method}: Film '{filmId}' has {count} additional YouTube id(s) this edit did not list; not saved.",
            nameof(StaleYouTubeAlternates), filmId, unexpected.Length);
        return new FilmUpdateResult(
            FilmUpdateStatus.Conflict,
            StaleYouTubeAlternatesMessage,
            UnexpectedAdditionalYouTubeIds: unexpected);
    }

    /// <summary>
    /// The film this replace wrote, or a result and no film when the edit was not saved.
    /// </summary>
    private readonly record struct FilmPersist(FilmUpdateResult Result, Film? Film, bool FieldsUnchanged = false);

    /// <summary>
    /// Re-reads the film and applies this request onto that instance, then replaces it with that instance's ETag.
    /// A trailer keep-list is a 409, before the apply, when that read has a trailer id the client did not list.
    /// Any other edit keeps the name, social flags and trailers already on that read. NotFound when the film was
    /// deleted after this request read it, so the edit does not re-create it.
    /// </summary>
    private async Task<FilmPersist> SaveKeepingAttachedTrailers(
        Guid filmId,
        FilmChangeRequest change,
        IReadOnlySet<Guid> readTrailerIds,
        TmdbMovieMetadata? metadata,
        IdentityFieldSkip skip,
        CancellationToken cancellationToken,
        bool refillEmptyAlternativeTitles = false)
    {
        var guardingTrailers = change.Trailers is not null;
        for (var attempt = 1; attempt <= MaxSaveAttempts; attempt++)
        {
            var latest = await filmRepository.GetFilmForUpdate(filmId);
            if (latest is null)
            {
                logger.LogWarning(
                    "{method}: Film '{filmId}' was deleted during the edit; not saved.",
                    nameof(SaveKeepingAttachedTrailers), filmId);
                return new FilmPersist(new FilmUpdateResult(FilmUpdateStatus.NotFound), null);
            }

            if (guardingTrailers)
            {
                var unexpected = TrailerIdsTheClientDidNotList(latest.Film, change.ExpectedTrailerIds);
                if (unexpected.Length > 0)
                {
                    return new FilmPersist(StaleTrailers(filmId, unexpected), null);
                }
            }

            if (change.AdditionalYouTube is not null)
            {
                var expected = change.ExpectedAdditionalYouTubeIds is null
                    ? new HashSet<string>(StringComparer.Ordinal)
                    : change.ExpectedAdditionalYouTubeIds.ToHashSet(StringComparer.Ordinal);
                var unexpectedYouTube = latest.Film.AdditionalYouTube?
                    .Select(item => item.YouTubeId)
                    .Where(id => !expected.Contains(id))
                    .ToArray() ?? [];
                if (unexpectedYouTube.Length > 0)
                {
                    return new FilmPersist(StaleYouTubeAlternates(filmId, unexpectedYouTube), null);
                }
            }

            if (!guardingTrailers)
            {
                var attached = latest.Film.Trailers?.Count(trailer => !readTrailerIds.Contains(trailer.Id)) ?? 0;
                if (attached > 0)
                {
                    logger.LogWarning(
                        "{method}: Keeping {count} trailer(s) attached to film '{filmId}' during this edit.",
                        nameof(SaveKeepingAttachedTrailers), attached, filmId);
                }
            }

            var heldYouTube = await YouTubeAlternateOwnership.ConflictMessageIfHeld(
                urlMembershipLookup,
                YouTubeAlternateOwnership.NewFilmAlternateIds(latest.Film, change),
                [latest.Film.Id],
                cancellationToken);
            if (heldYouTube is not null)
            {
                return new FilmPersist(new FilmUpdateResult(FilmUpdateStatus.Conflict, heldYouTube), null);
            }

            var before = EditSnapshot.Of(latest.Film);
            if (!TryApply(latest.Film, change, out _, out var applyError))
            {
                return new FilmPersist(new FilmUpdateResult(FilmUpdateStatus.BadRequest, applyError), null);
            }

            if (metadata is not null)
            {
                IdentityMetadataFill.Fill(latest.Film, metadata, skip, refillEmptyAlternativeTitles);
            }

            var fieldsUnchanged = before == EditSnapshot.Of(latest.Film);
            if (await filmRepository.TryReplace(latest.Film, latest.ETag))
            {
                return new FilmPersist(
                    new FilmUpdateResult(FilmUpdateStatus.Accepted), latest.Film, fieldsUnchanged);
            }
        }

        throw new InvalidOperationException($"Film '{filmId}' kept changing during the edit; not saved.");
    }

    /// <summary>
    /// Publisher fields (shared with news organisations and TV shows), then the playable fields a film has.
    /// Release may be a year or a date. Ids, links and trailers are <see cref="FilmLinkChangeApplier"/>.
    /// Validates first, so a 400 leaves the film untouched.
    /// </summary>
    internal static bool TryApply(
        Film film,
        FilmChangeRequest change,
        out PostStatusChange postStatus,
        out string? error)
    {
        postStatus = PostStatusChange.None;
        if (!PlayableChangeApplier.TryParseRelease(change.Release, allowYear: true, out var release, out error) ||
            !PlayableChangeApplier.TryParseDuration(change.Duration, out var length, out error) ||
            !TryParseImage(change.Image, out var image, out error) ||
            !FilmLinkChangeApplier.TryValidate(film, change, out error))
        {
            return false;
        }

        // IMDb / TMDB ids, links and trailers.
        FilmLinkChangeApplier.Apply(film, change);

        // Publisher fields include publisher, description and removed.
        PublisherChangeApplier.Apply(film, change);
        if (image.Specified)
        {
            film.Image = image.Value;
        }
        postStatus = PostStatusApplier.Apply(
            film, change.Posted, change.Tweeted, change.BlueskyPosted, change.UnBluesky, change.MarkUnTweeted);

        if (release is not null)
        {
            film.SetRelease(release);
        }

        if (length is not null)
        {
            film.Length = length.Value;
        }

        if (change.Explicit != null)
        {
            film.Explicit = change.Explicit.Value;
        }

        if (change.Ignored != null)
        {
            film.Ignored = change.Ignored.Value;
        }

        if (change.Subjects != null)
        {
            film.ApplyUserSubjects(change.Subjects);
        }

        if (change.Guests != null)
        {
            film.Guests = PlayableChangeApplier.NormaliseGuests(change.Guests);
        }

        return true;
    }

    /// <summary>
    /// Omitted (null) is unchanged. <c>""</c> clears. Anything else must be an absolute http(s) URL (RPP #1435).
    /// </summary>
    internal static bool TryParseImage(string? image, out (bool Specified, Uri? Value) parsed, out string? error)
    {
        parsed = default;
        error = null;
        if (image is null)
        {
            return true;
        }

        var text = image.Trim();
        if (text.Length == 0)
        {
            parsed = (true, null);
            return true;
        }

        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            error = "Image must be an absolute http(s) URL, or blank to clear.";
            return false;
        }

        parsed = (true, uri);
        return true;
    }
}
