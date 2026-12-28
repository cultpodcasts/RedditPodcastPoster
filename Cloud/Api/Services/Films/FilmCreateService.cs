using RedditPodcastPoster.EntitySearchIndexer.D1Search;
using System.Text.RegularExpressions;
using Api.Models;
using Api.Services.Catalogue;
using Api.Services.Episodes;
using Microsoft.Extensions.Logging;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Catalogue.Authority;
using RedditPodcastPoster.Catalogue.Authority.Imdb;
using RedditPodcastPoster.Catalogue.Identity;
using RedditPodcastPoster.CloudflareRedirect.Models;
using RedditPodcastPoster.EntitySearchIndexer.Extensions;
using RedditPodcastPoster.EntitySearchIndexer.Services;
using RedditPodcastPoster.Models.Cosmos;
using RedditPodcastPoster.Models.Films;
using RedditPodcastPoster.Persistence.Abstractions.FileKeys;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.Tmdb.Models;
using RedditPodcastPoster.UrlSubmission.Services;

namespace Api.Services.Films;

/// <summary>
/// Creates an empty film from a TMDB / IMDb identity (RPP #1413), without moving an episode, so a trailer for a film the
/// catalogue does not have yet can attach with <c>POST episode/{p}/{e}/trailer {filmId}</c>. The film has no services,
/// video, trailers or episode: it indexes and renders without a main video.
/// <list type="number">
/// <item>With <c>tmdbId</c> / <c>imdbId</c>: refuse when a film already has either id (409 naming that film), read the
/// TMDB movie (<see cref="IIdentityMetadataEnricher"/>; none is 404; when both ids are sent they must name the same
/// movie, else 400; an IMDb id sent alone that TMDB does not have takes its title and year from IMDb instead, with no
/// TMDB id (a TMDB read that fails is a retryable 503, never this fallback; RPP #2118), and is refused when IMDb does not return it or lists it as something other than a film), then name, description, release, runtime, image,
/// publisher and alternative titles come from it (<see cref="IdentityMetadataFill"/>, the same fill as Move to film
/// and the film PATCH, so the release is the identity's date, or its year when only the year is known; RPP #1410).</item>
/// <item>With a <c>title</c> and no ids: the same identity gate as Move to film (<see cref="FilmMoveTarget"/>): a
/// confident match supplies ids; an ambiguous one returns the candidates and writes nothing; <c>select</c> /
/// <c>continue</c> / <c>cancel</c> are honoured on a re-POST. When the lookup yields no TMDB or IMDb id (nothing
/// matched, or it failed) the result is 404 and nothing is written, unless the request says <c>continue</c>, the
/// curator's explicit opt-in to a film with no identity.</item>
/// <item>The name is the request title, else the identity title (no '/'). A film with the same name (case-insensitive)
/// is a 409 naming it. A name no film holds is then checked against the live <c>film/{name}</c> redirects
/// (<c>ICatalogueNameRedirectGuard</c>, #1791): a blocked or unreadable one is a 409 with nothing written.</item>
/// <item>One conditional create under an id derived from the name (<see cref="EpisodeTrailerAttachService.NewFilmId"/>),
/// so overlapping creates converge on one document; the loser is a 409 naming the winner (or the film renamed since;
/// a deleted winner is a retryable 409 with no film; see <see cref="FilmCreateRace"/>).</item>
/// <item>Push the film's search document. On failure the film is kept and the result reports
/// <c>FailureIndexing</c>; a film save, the Indexer's scheduled film push or FilmSearchPusher puts it in search.</item>
/// </list>
/// Re-sending the same identity is safe: it is a 409 carrying the existing film's id, and writes nothing.
/// </summary>
public partial class FilmCreateService(
    IFilmRepository filmRepository,
    ICatalogueIdentityEnricher identityEnricher,
    IIdentityMetadataEnricher identityMetadata,
    IImdbSuggestionClient imdb,
    IFileKeyAllocator fileKeyAllocator,
    IPlayableSearchDocumentSwap searchSwap,
    ID1SearchSyncClient d1SearchSync,
    ICatalogueNameRedirectGuard nameRedirectGuard,
    ILogger<FilmCreateService> logger) : IFilmCreateService
{
    [GeneratedRegex(@"^tt\d+$", RegexOptions.CultureInvariant)]
    private static partial Regex ImdbIdPattern();

    public async Task<FilmCreateResult> CreateAsync(FilmCreateCommand command, CancellationToken cancellationToken)
    {
        try
        {
            var request = command.Request;
            var imdbId = string.IsNullOrWhiteSpace(request.ImdbId) ? null : request.ImdbId.Trim().ToLowerInvariant();
            var title = string.IsNullOrWhiteSpace(request.Title) ? null : request.Title.Trim();
            if (request.TmdbId is <= 0)
            {
                return BadRequest("tmdbId must be a positive number");
            }

            if (imdbId is not null && !ImdbIdPattern().IsMatch(imdbId))
            {
                return BadRequest("imdbId must be 'tt' followed by digits");
            }

            // The request title is the film name (or the lookup title): refuse a bad one before any TMDB or Cosmos call.
            if (title is not null && ValidateName(title) is { } badTitle)
            {
                return badTitle;
            }

            var hasIdentity = request.TmdbId is not null || imdbId is not null;
            if (!hasIdentity && title is null)
            {
                return BadRequest("Give tmdbId or imdbId, or a title to look up");
            }

            var publisher = string.IsNullOrWhiteSpace(request.Publisher) ? null : request.Publisher.Trim();
            return hasIdentity
                ? await CreateFromIdentityIdsAsync(request.TmdbId, imdbId, title, publisher, cancellationToken)
                : await CreateFromTitleAsync(title!, publisher, request, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "{method}: Failed to create a film.", nameof(CreateAsync));
            return new FilmCreateResult(FilmCreateStatus.Failed);
        }
    }

    private async Task<FilmCreateResult> CreateFromIdentityIdsAsync(
        int? tmdbId,
        string? imdbId,
        string? title,
        string? publisher,
        CancellationToken cancellationToken)
    {
        // Cheap clash check first: a known identity never spends a TMDB call.
        if (await FindIdentityClash(tmdbId, imdbId, cancellationToken) is { } early)
        {
            return IdentityClash(early);
        }

        // An IMDb id sent alone may fall back to IMDb, so "TMDB has no movie" must be told apart from "TMDB could not
        // be read": the read for it throws on failure.
        var imdbAlone = tmdbId is null && imdbId is not null;
        TmdbMovieMetadata? metadata;
        try
        {
            metadata = imdbAlone
                ? await identityMetadata.ReadFilmAsync(null, imdbId, cancellationToken)
                : await identityMetadata.FetchFilmAsync(tmdbId, imdbId, cancellationToken);
        }
        catch (Exception ex) when (imdbAlone && !cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(ex,
                "{method}: TMDB could not be read for '{imdbId}'; nothing written.",
                nameof(CreateFromIdentityIdsAsync), imdbId);
            return new FilmCreateResult(
                FilmCreateStatus.IdentityUnavailable,
                Error: "TMDB could not be read, so nothing was created: send the request again shortly")
            {
                Retryable = true
            };
        }

        var fromImdb = false;
        if (metadata is null && imdbAlone)
        {
            var (stop, imdbMetadata) = await FetchImdbFilmAsync(imdbId!, cancellationToken);
            if (stop is not null)
            {
                return stop;
            }

            metadata = imdbMetadata;
            fromImdb = true;
        }

        if (metadata is null)
        {
            return new FilmCreateResult(
                FilmCreateStatus.IdentityNotFound,
                Error: "No film was found for that TMDB / IMDb id");
        }

        // Both ids sent: the read above used the TMDB id only. Confirm the IMDb id names the same movie, so a film is
        // never stored with two identities that disagree.
        if (tmdbId is not null && imdbId is not null)
        {
            var byImdb = await identityMetadata.FetchFilmAsync(null, imdbId, cancellationToken);
            if (byImdb is null)
            {
                return new FilmCreateResult(
                    FilmCreateStatus.IdentityNotFound,
                    Error: "No film was found for that IMDb id, so it cannot be checked against the TMDB id");
            }

            if (byImdb.Id != metadata.Id)
            {
                return BadRequest("tmdbId and imdbId identify different films");
            }
        }

        // An IMDb-only request learns its TMDB id from the lookup; check that one too.
        if (tmdbId is null && !fromImdb && await FindIdentityClash(metadata.Id, null, cancellationToken) is { } late)
        {
            return IdentityClash(late);
        }

        var name = title ?? metadata.Title?.Trim() ?? string.Empty;
        var nameStop = ValidateName(name);
        if (nameStop is not null)
        {
            return nameStop;
        }

        if (await NameClash(name, cancellationToken) is { } nameClash)
        {
            return nameClash;
        }

        // Only a name no film holds reaches here. A name that is a live film/{name} redirect source would send the new
        // film's URLs elsewhere (#1791): refuse before a file key is allocated or anything is saved.
        if (FilmMoveTarget.RedirectRefusal(await nameRedirectGuard.Check(CatalogueRedirectKind.Film, name)) is { } refused)
        {
            return FromMoveStop(refused);
        }

        var film = new Film(name) { Description = string.Empty };
        film.TmdbId = tmdbId ?? (metadata.Id > 0 ? metadata.Id : null);
        film.ImdbId = imdbId;
        if (publisher is not null)
        {
            film.PublisherName = publisher;
        }

        // IMDb gives no alternative titles: leave them never-set, so a later TMDB id can still fill them.
        IdentityMetadataFill.Fill(film, metadata, new IdentityFieldSkip(AlternativeTitles: fromImdb));
        return await PersistAsync(film, cancellationToken);
    }

    /// <summary>
    /// The fallback for a film IMDb has and TMDB does not: IMDb's own title and year, under no TMDB id. The id must
    /// come back from IMDb exactly, so a mistyped one is never stored.
    /// </summary>
    private async Task<(FilmCreateResult? Stop, TmdbMovieMetadata? Metadata)> FetchImdbFilmAsync(
        string imdbId,
        CancellationToken cancellationToken)
    {
        var match = await ImdbFilmLookup.FindAsync(imdb, imdbId, cancellationToken);
        if (match is null)
        {
            logger.LogWarning(
                "{method}: Neither TMDB nor IMDb returned a film for '{imdbId}'.", nameof(FetchImdbFilmAsync), imdbId);
            return (new FilmCreateResult(
                FilmCreateStatus.IdentityNotFound,
                Error: "Neither TMDB nor IMDb returned a film for that IMDb id"), null);
        }

        if (!ImdbFilmLookup.IsFilmType(match))
        {
            return (BadRequest($"That IMDb id is not a film (IMDb type: {match.Type ?? "unknown"})"), null);
        }

        return (null, ImdbFilmLookup.ToMetadata(match));
    }

    private async Task<FilmCreateResult> CreateFromTitleAsync(
        string title,
        string? publisher,
        FilmCreateRequest request,
        CancellationToken cancellationToken)
    {
        var (stop, name, admission) = await FilmMoveTarget.PrepareNewFilm(
            null,
            null,
            new EpisodeFilmMoveRequest
            {
                Title = title,
                IdentityDecision = request.IdentityDecision,
                SelectedIdentityKey = request.SelectedIdentityKey
            },
            filmRepository,
            identityEnricher,
            nameRedirectGuard,
            logger,
            cancellationToken);
        if (stop is not null)
        {
            return FromMoveStop(stop);
        }

        var film = new Film(name) { Description = string.Empty };
        if (publisher is not null)
        {
            film.PublisherName = publisher;
        }

        FilmMoveTarget.ApplyIdentity(film, admission, identityEnricher, logger);

        // This endpoint creates a film from an identity. A lookup that finds nothing (or fails) must not leave a blank
        // film under a name-derived id that a re-send could never complete (the name would clash): it is a 404 unless the
        // curator explicitly chose to continue without an identity.
        if (film.TmdbId is null && string.IsNullOrWhiteSpace(film.ImdbId) &&
            CatalogueIdentityChoices.Parse(request.IdentityDecision) != CatalogueIdentityChoice.Continue)
        {
            logger.LogWarning(
                "{method}: No identity found for new film '{name}'; nothing written.", nameof(CreateFromTitleAsync), name);
            return new FilmCreateResult(
                FilmCreateStatus.IdentityNotFound,
                Error: "No film was found for that title; send tmdbId/imdbId, or identityDecision=continue to create without identity");
        }

        if (await FindIdentityClash(film.TmdbId, film.ImdbId, cancellationToken) is { } clash)
        {
            return IdentityClash(clash);
        }

        await FilmMoveTarget.ApplyIdentityMetadataAsync(film, identityMetadata, cancellationToken);
        return await PersistAsync(film, cancellationToken);
    }

    private async Task<FilmCreateResult> PersistAsync(Film film, CancellationToken cancellationToken)
    {
        // Same deterministic id as a film created by Attach as trailer, so overlapping creates converge.
        film.Id = EpisodeTrailerAttachService.NewFilmId(film.Name);
        CatalogueCreated.Stamp(film);
        film.FileKey = await fileKeyAllocator.Allocate(FileKeyKind.Film, film.Name, film.Id);

        if (!await filmRepository.TryCreate(film))
        {
            return await LostCreate(film);
        }

        logger.LogInformation(
            "{method}: Created film '{filmId}' '{name}' (imdb={imdbId}, tmdb={tmdbId}) from identity.",
            nameof(PersistAsync), film.Id, film.Name, film.ImdbId, film.TmdbId);

        var pushed = await searchSwap.UploadAsync([CataloguePlayableSearchDocument.For(film)], cancellationToken);
        await CatalogueD1Mirror.UpsertAsync(d1SearchSync, logger, nameof(PersistAsync), [D1SearchDocuments.For(film)]);
        if (!pushed)
        {
            logger.LogError(
                "{method}: Search push failed for new film '{filmId}'. The film is kept; a film save or the film push indexes it.",
                nameof(PersistAsync), film.Id);
            return new FilmCreateResult(FilmCreateStatus.Failed, film.Id, film.Name, FailureIndexing: true);
        }

        return new FilmCreateResult(FilmCreateStatus.Accepted, film.Id, film.Name);
    }

    /// <summary>
    /// The conditional create lost. The id is derived from the name, so what holds it now is the winner of the race, a
    /// film renamed since (a 409 naming it under its current name), or nothing (deleted: a retryable 409 with no film).
    /// </summary>
    private async Task<FilmCreateResult> LostCreate(Film film)
    {
        var existing = await filmRepository.GetFilm(film.Id);
        switch (FilmCreateRace.Classify(existing, film.Name))
        {
            case FilmCreateRaceKind.Gone:
                logger.LogWarning(
                    "{method}: Film '{filmId}' '{name}' vanished after a lost create.",
                    nameof(LostCreate), film.Id, film.Name);
                return new FilmCreateResult(FilmCreateStatus.Conflict, Error: FilmCreateRace.GoneMessage);
            case FilmCreateRaceKind.Renamed:
                logger.LogWarning(
                    "{method}: Film '{filmId}' created as '{name}' is now named '{currentName}'.",
                    nameof(LostCreate), film.Id, film.Name, existing!.Name);
                return new FilmCreateResult(
                    FilmCreateStatus.Conflict,
                    existing.Id,
                    existing.Name,
                    FilmCreateRace.RenamedMessage(film.Name, existing.Name));
            default:
                logger.LogWarning(
                    "{method}: Film '{filmId}' '{name}' was created by another request.",
                    nameof(LostCreate), film.Id, film.Name);
                return new FilmCreateResult(
                    FilmCreateStatus.Conflict,
                    existing!.Id,
                    existing.Name,
                    "A film with this name already exists");
        }
    }

    private async Task<Film?> FindIdentityClash(int? tmdbId, string? imdbId, CancellationToken cancellationToken)
    {
        if (tmdbId is { } tmdb)
        {
            await foreach (var film in filmRepository.GetAllBy(x => x.TmdbId == tmdb)
                               .WithCancellation(cancellationToken))
            {
                return film;
            }
        }

        if (!string.IsNullOrWhiteSpace(imdbId))
        {
            var imdb = imdbId.Trim().ToLowerInvariant();
            await foreach (var film in filmRepository.GetAllBy(x => x.ImdbId == imdb)
                               .WithCancellation(cancellationToken))
            {
                return film;
            }
        }

        return null;
    }

    private async Task<FilmCreateResult?> NameClash(string name, CancellationToken cancellationToken)
    {
        var clashes = await PublisherNameAttachLookup.FindByName(filmRepository, name, cancellationToken);
        if (clashes.Count == 0)
        {
            return null;
        }

        logger.LogWarning("{method}: A film named '{name}' already exists.", nameof(NameClash), name);
        return new FilmCreateResult(
            FilmCreateStatus.Conflict,
            clashes[0].Id,
            clashes[0].Name,
            "A film with this name already exists");
    }

    private static FilmCreateResult? ValidateName(string name)
    {
        if (name.Length == 0)
        {
            return BadRequest("Film name is required");
        }

        return name.Contains('/')
            ? BadRequest("Film name cannot contain '/'; send a title")
            : null;
    }

    private static FilmCreateResult IdentityClash(Film existing) =>
        new(FilmCreateStatus.Conflict, existing.Id, existing.Name, "A film with this TMDB / IMDb id already exists");

    private static FilmCreateResult FromMoveStop(EpisodeFilmMoveResult stop) => stop.Status switch
    {
        EpisodeFilmMoveStatus.IdentityDecisionRequired =>
            new FilmCreateResult(FilmCreateStatus.IdentityDecisionRequired, IdentityHold: stop.IdentityHold),
        EpisodeFilmMoveStatus.Cancelled => new FilmCreateResult(FilmCreateStatus.Cancelled),
        EpisodeFilmMoveStatus.Conflict =>
            new FilmCreateResult(FilmCreateStatus.Conflict, stop.FilmId, stop.Name, stop.Error)
            {
                Retryable = stop.Retryable,
                RedirectKey = stop.RedirectKey,
                RedirectTarget = stop.RedirectTarget
            },
        EpisodeFilmMoveStatus.BadRequest => BadRequest(stop.Error ?? "Invalid film name"),
        _ => new FilmCreateResult(FilmCreateStatus.Failed, Error: stop.Error)
    };

    private static FilmCreateResult BadRequest(string error) => new(FilmCreateStatus.BadRequest, Error: error);
}
