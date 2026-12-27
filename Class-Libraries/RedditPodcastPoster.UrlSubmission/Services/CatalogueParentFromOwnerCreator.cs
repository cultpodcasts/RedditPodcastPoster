using Microsoft.Extensions.Logging;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Models.Cosmos;
using RedditPodcastPoster.Models.News;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.Models.TvShows;
using RedditPodcastPoster.Persistence.Abstractions.Episodes;
using RedditPodcastPoster.Persistence.Abstractions.FileKeys;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.PodcastServices.Abstractions.Models;
using RedditPodcastPoster.UrlSubmission.Languages;
using RedditPodcastPoster.UrlSubmission.Models;

namespace RedditPodcastPoster.UrlSubmission.Services;

public interface ICatalogueParentFromOwnerCreator
{
    /// <summary>
    /// Creates a news organisation or TV show that claims the link's owner (staged submissions R2, #1682). With
    /// <c>PersistToDatabase</c> false, or a language probe, every check runs and the result carries the parent that
    /// would be saved, but nothing is allocated or written.
    /// </summary>
    Task<CreateParentFromOwnerResult> Create(
        CreateParentFromOwnerRequest request,
        IndexingContext indexingContext,
        SubmitOptions submitOptions,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Builds a new news organisation or TV show from a link whose Spotify show, Apple podcast or YouTube channel nobody
/// owns yet, so every later episode from that owner routes to it (<see cref="ICatalogueParentLookup.FindByOwner(EpisodeUrlOwnerIds)"/>).
/// Rules (Jon's, 31 Oct 2026): the owner ids are derived from the link (<see cref="IPodcastService.GetOwnerIds"/>),
/// never taken from the client; an owner any podcast (removed ones too) or any other parent holds is a conflict, never
/// a second claim; the new parent never has indexing switched on (<c>IndexAllEpisodes</c> false, no include-title
/// regex); YouTube claims the channel and never a playlist; the language gate runs before a new parent is written; the
/// file key is allocated just before the save. A <c>ParentId</c> never overwrites an existing parent. Nothing here sets
/// a date, so no datetime is stored. Not wired into any submit path yet: the staged commit calls it.
/// <para>
/// Business conflicts are outcomes, never exceptions. Podcasts are asked directly (by Spotify id, Apple id, or main or
/// additional YouTube channel, with no removed filter) and not through the routing winner, which is null when several
/// podcasts share a show. Resolving the ids can still throw (<c>ArgumentException</c> for an unsupported link,
/// <c>InvalidOperationException</c> when YouTube or Spotify cannot be read, such as quota or an outage). Nothing has been
/// written by then, so those propagate for the caller to retry.
/// </para>
/// <para>
/// Known window: detection is check-then-act and Cosmos has no unique constraint on an owner id or a name, so two
/// creates for the same owner with <em>different</em> <c>ParentId</c>s that interleave can both save; every later submit
/// for that owner then throws <c>AmbiguousParentNameException</c> until a curator removes one. A per-item etag in the
/// staged commit does not cover two different staged items for one owner. Creates with the <em>same</em>
/// <c>ParentId</c> are safe (the key claim and the upsert are idempotent), so the staged commit should derive
/// <c>ParentId</c> deterministically from the owner (kind plus owner id) rather than per staged item; that closes the
/// window without a delete here.
/// </para>
/// </summary>
public sealed class CatalogueParentFromOwnerCreator(
    IPodcastService podcastService,
    IPodcastRepository podcastRepository,
    ICatalogueParentLookup catalogueParentLookup,
    INewsOrganisationRepository newsOrganisations,
    ITvShowRepository tvShows,
    ICatalogueLanguageGate languageGate,
    IFileKeyAllocator fileKeyAllocator,
    ICatalogueParentNameGuard nameGuard,
    ILogger<CatalogueParentFromOwnerCreator> logger) : ICatalogueParentFromOwnerCreator
{
    public async Task<CreateParentFromOwnerResult> Create(
        CreateParentFromOwnerRequest request,
        IndexingContext indexingContext,
        SubmitOptions submitOptions,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(indexingContext);
        ArgumentNullException.ThrowIfNull(submitOptions);

        if (request.Kind is not (CatalogueParentKind.NewsOrganisation or CatalogueParentKind.TvShow))
        {
            return new CreateParentFromOwnerResult(CreateParentFromOwnerOutcome.UnsupportedKind);
        }

        if (submitOptions.LanguageChoice == CatalogueLanguageChoice.Cancel)
        {
            return new CreateParentFromOwnerResult(CreateParentFromOwnerOutcome.Cancelled);
        }

        // R2a: the ids come from the link. The client's echo is only compared.
        var ids = await podcastService.GetOwnerIds(request.Url, indexingContext);
        if (ids.IsEmpty)
        {
            return new CreateParentFromOwnerResult(CreateParentFromOwnerOutcome.NoOwner, OwnerIds: ids);
        }

        if (request.ClientOwnerIds is { } echoed && !EchoMatches(echoed, ids))
        {
            logger.LogWarning(
                "Create-parent-from-owner for '{Url}': client owner ids differ from the ids derived from the link.",
                request.Url);
            return new CreateParentFromOwnerResult(CreateParentFromOwnerOutcome.OwnerMismatch, OwnerIds: ids);
        }

        // R2b: any podcast holding the owner, removed or not, means the link was never unrecognised; the curator
        // moves it instead.
        var podcastIds = await FindHoldingPodcastIds(ids);
        if (podcastIds.Count > 0)
        {
            return new CreateParentFromOwnerResult(
                CreateParentFromOwnerOutcome.PodcastOwnsOwner,
                OwnerIds: ids,
                ConflictPodcastId: podcastIds.Count == 1 ? podcastIds[0] : null,
                ConflictPodcastIds: podcastIds);
        }

        // R2b: another news organisation, news show or TV show (main or additional YouTube channel) holding it.
        var holder = await FindHolder(ids);
        if (holder.Ambiguous is { } ambiguous)
        {
            return new CreateParentFromOwnerResult(
                CreateParentFromOwnerOutcome.ParentOwnsOwner, OwnerIds: ids, ConflictParentIds: ambiguous);
        }

        if (holder.Match is { } held)
        {
            if (request.ParentId == held.Parent.Id)
            {
                // An earlier attempt saved this parent: the same id and kind is a retry, not a conflict.
                return held.Kind == request.Kind
                    ? new CreateParentFromOwnerResult(CreateParentFromOwnerOutcome.AlreadyCreated, held, ids)
                    : ParentIdTaken(held, ids);
            }

            return new CreateParentFromOwnerResult(
                CreateParentFromOwnerOutcome.ParentOwnsOwner,
                OwnerIds: ids,
                ConflictParentKind: held.Kind,
                ConflictParentIds: [held.Parent.Id]);
        }

        // The save is an upsert, so an id already used by any parent (any kind) is never written over: not when a
        // curator has since edited the parent a first attempt created, and not when the id belongs to another kind.
        if (request.ParentId is { } requestedId &&
            await catalogueParentLookup.FindById(requestedId) is { } idTaken)
        {
            return ParentIdTaken(idTaken, ids);
        }

        var name = FirstNonBlank(request.Name, ids.YouTubeChannelTitle);
        if (name is null)
        {
            return new CreateParentFromOwnerResult(CreateParentFromOwnerOutcome.NameRequired, OwnerIds: ids);
        }

        var sameName = await FindSameName(name);
        if (sameName.Ids.Count > 0)
        {
            return new CreateParentFromOwnerResult(
                CreateParentFromOwnerOutcome.NameTaken,
                OwnerIds: ids,
                ConflictParentKind: sameName.Kind,
                ConflictParentIds: sameName.Ids);
        }

        // #1792: a name that is a live redirect source (an earlier rename left news/A or tv/A pointing elsewhere) would
        // have the new parent's URLs redirected away. Checked after the owner / id / name matches above (so an existing
        // parent or a resume never reads the redirect store) and before the language gate, file key and save. Where
        // the host has no redirect store the guard is the no-op default and always clear.
        cancellationToken.ThrowIfCancellationRequested();
        var nameCheck = await nameGuard.Check(
            request.Kind == CatalogueParentKind.NewsOrganisation
                ? CatalogueCreationKind.NewsOrganisation
                : CatalogueCreationKind.TvShow,
            name,
            cancellationToken);
        if (!nameCheck.IsClear)
        {
            return new CreateParentFromOwnerResult(
                nameCheck.Outcome == CatalogueParentNameOutcome.Blocked
                    ? CreateParentFromOwnerOutcome.RedirectConflict
                    : CreateParentFromOwnerOutcome.RedirectCheckUnavailable,
                OwnerIds: ids,
                RedirectRefusal: CatalogueNameRedirectRefusal.From(nameCheck));
        }

        var parentNoun = request.Kind == CatalogueParentKind.NewsOrganisation ? "News organisation" : "TV show";
        var childNoun = request.Kind == CatalogueParentKind.NewsOrganisation ? "Report" : "Episode";
        var admission = CatalogueLanguageAdmission.Proceed();
        if (submitOptions.EnforceLanguageGate)
        {
            admission = await languageGate.Evaluate(
                CatalogueLanguageTextReader.ForParentAndChild(
                    name, null, request.ChildTitle, request.ChildDescription, parentNoun, childNoun),
                creatingNewParent: true,
                submitOptions,
                cancellationToken);
            if (admission.Hold)
            {
                return new CreateParentFromOwnerResult(
                    CreateParentFromOwnerOutcome.LanguageHold, OwnerIds: ids, LanguageHold: admission.Prompt);
            }
        }

        var indexing = OwnerOnlyIndexing(ids);
        Publisher parent;
        if (request.Kind == CatalogueParentKind.NewsOrganisation)
        {
            // Same creation defaults as a news organisation a submit creates (bypass short checks, hero on).
            var organisation = new NewsOrganisation(name)
            {
                Indexing = CatalogueIndexingSource.ApplyNewsOrganisationCreationDefaults(indexing)
            };
            parent = organisation;
        }
        else
        {
            parent = new TvShow(name) { Indexing = indexing };
        }

        if (request.ParentId is { } parentId)
        {
            parent.Id = parentId;
        }

        if (admission.LanguageCode != null)
        {
            parent.Language = admission.LanguageCode;
        }

        if (submitOptions.PersistToDatabase && !submitOptions.LanguageProbe)
        {
            parent.FileKey = await fileKeyAllocator.Allocate(
                request.Kind == CatalogueParentKind.NewsOrganisation ? FileKeyKind.NewsOrganisation : FileKeyKind.TvShow,
                parent.Name,
                parent.Id);
            switch (parent)
            {
                case NewsOrganisation organisation:
                    await newsOrganisations.Save(organisation);
                    break;
                case TvShow show:
                    await tvShows.Save(show);
                    break;
            }

            logger.LogInformation(
                "Created {Kind} '{Name}' ({ParentId}) from owner of '{Url}'.",
                request.Kind, parent.Name, parent.Id, request.Url);
        }

        var match = parent switch
        {
            NewsOrganisation organisation => CatalogueParentMatch.For(organisation),
            TvShow show => CatalogueParentMatch.For(show),
            _ => throw new InvalidOperationException($"Unsupported catalogue parent '{parent.GetType().Name}'.")
        };
        return new CreateParentFromOwnerResult(
            CreateParentFromOwnerOutcome.Created,
            match,
            ids,
            DefaultLanguageFromDetection: admission.SetsDefaultLanguage);
    }

    /// <summary>
    /// Only the owner id the link carries, never a playlist (R2e), with indexing off and no include-title regex
    /// (R2d-HARD). Built from nothing the request supplies.
    /// </summary>
    private static CatalogueIndexingSource OwnerOnlyIndexing(EpisodeUrlOwnerIds ids)
    {
        var indexing = new CatalogueIndexingSource
        {
            IndexAllEpisodes = false,
            EpisodeIncludeTitleRegex = null,
            YouTubePlaylistId = null
        };
        if (!string.IsNullOrWhiteSpace(ids.YouTubeChannelId))
        {
            indexing.YouTubeChannelId = ids.YouTubeChannelId;
        }
        else if (!string.IsNullOrWhiteSpace(ids.SpotifyShowId))
        {
            indexing.SpotifyId = ids.SpotifyShowId;
        }
        else
        {
            indexing.AppleId = ids.ApplePodcastId;
        }

        return indexing;
    }

    private static CreateParentFromOwnerResult ParentIdTaken(CatalogueParentMatch existing, EpisodeUrlOwnerIds ids) =>
        new(CreateParentFromOwnerOutcome.ParentIdTaken,
            OwnerIds: ids,
            ConflictParentKind: existing.Kind,
            ConflictParentIds: [existing.Parent.Id]);

    /// <summary>
    /// Every podcast holding the owner: the Spotify show, the Apple podcast, or the YouTube channel as its main or one
    /// of its additional channels (whole channel or playlist-scoped). No removed filter, and not the routing winner.
    /// </summary>
    private async Task<IReadOnlyList<Guid>> FindHoldingPodcastIds(EpisodeUrlOwnerIds ids)
    {
        System.Linq.Expressions.Expression<Func<Podcast, bool>> holds;
        if (!string.IsNullOrWhiteSpace(ids.YouTubeChannelId))
        {
            holds = PodcastCosmosFilters.HoldsYouTubeChannel(ids.YouTubeChannelId);
        }
        else if (!string.IsNullOrWhiteSpace(ids.SpotifyShowId))
        {
            var spotifyShowId = ids.SpotifyShowId;
            holds = podcast => podcast.SpotifyId == spotifyShowId;
        }
        else
        {
            var applePodcastId = ids.ApplePodcastId;
            holds = podcast => podcast.AppleId == applePodcastId;
        }

        var found = new List<Guid>();
        await foreach (var podcast in podcastRepository.GetAllBy(holds))
        {
            found.Add(podcast.Id);
        }

        return found.Distinct().Order().ToArray();
    }

    private static bool EchoMatches(EpisodeUrlOwnerIds echoed, EpisodeUrlOwnerIds derived) =>
        (string.IsNullOrWhiteSpace(echoed.SpotifyShowId) ||
         string.Equals(echoed.SpotifyShowId, derived.SpotifyShowId, StringComparison.Ordinal)) &&
        (echoed.ApplePodcastId == null || echoed.ApplePodcastId == derived.ApplePodcastId) &&
        (string.IsNullOrWhiteSpace(echoed.YouTubeChannelId) ||
         string.Equals(echoed.YouTubeChannelId, derived.YouTubeChannelId, StringComparison.Ordinal));

    private async Task<(CatalogueParentMatch? Match, IReadOnlyList<Guid>? Ambiguous)> FindHolder(EpisodeUrlOwnerIds ids)
    {
        try
        {
            return (await catalogueParentLookup.FindByOwner(ids), null);
        }
        catch (AmbiguousParentNameException ex)
        {
            return (null, ex.ParentIds);
        }
    }

    private async Task<(CatalogueParentKind? Kind, IReadOnlyList<Guid> Ids)> FindSameName(string name)
    {
        try
        {
            var match = await catalogueParentLookup.FindByName(name);
            return match == null ? (null, []) : (match.Kind, [match.Parent.Id]);
        }
        catch (AmbiguousParentNameException ex)
        {
            return (null, ex.ParentIds);
        }
    }

    private static string? FirstNonBlank(params string?[] values) =>
        values.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value))?.Trim();
}
