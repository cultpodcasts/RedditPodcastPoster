using Microsoft.Extensions.Logging;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Models.Cosmos;
using RedditPodcastPoster.Models.News;
using RedditPodcastPoster.Models.TvShows;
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
/// Rules (Jon's, 31 Oct 2026): the owner ids are re-derived from the link, never taken from the client; an owner a
/// podcast or another parent already holds is a conflict, never a second claim; the new parent never has indexing
/// switched on (<c>IndexAllEpisodes</c> false, no include-title regex); YouTube claims the channel and never a
/// playlist; the language gate runs before a new parent is written; the file key is allocated just before the save.
/// Nothing here sets a date, so no datetime is stored. Not wired into any submit path yet: the staged commit calls it.
/// </summary>
public sealed class CatalogueParentFromOwnerCreator(
    IPodcastService podcastService,
    ICatalogueParentLookup catalogueParentLookup,
    INewsOrganisationRepository newsOrganisations,
    ITvShowRepository tvShows,
    ICatalogueLanguageGate languageGate,
    IFileKeyAllocator fileKeyAllocator,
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
        var owner = await podcastService.GetEpisodeUrlOwner(request.Url, indexingContext);
        var ids = owner.Ids;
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

        // R2b: a podcast holding the owner means the link was never unrecognised; the curator moves it instead.
        if (owner.Podcast is { } podcast)
        {
            return new CreateParentFromOwnerResult(
                CreateParentFromOwnerOutcome.PodcastOwnsOwner, OwnerIds: ids, ConflictPodcastId: podcast.Id);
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
            // An earlier attempt that saved the parent: the same id and kind is a retry, not a conflict.
            if (request.ParentId is { } retryId && held.Parent.Id == retryId && held.Kind == request.Kind)
            {
                return new CreateParentFromOwnerResult(
                    CreateParentFromOwnerOutcome.AlreadyCreated, held, ids);
            }

            return new CreateParentFromOwnerResult(
                CreateParentFromOwnerOutcome.ParentOwnsOwner,
                OwnerIds: ids,
                ConflictParentKind: held.Kind,
                ConflictParentIds: [held.Parent.Id]);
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
