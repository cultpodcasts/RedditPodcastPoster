using System.Text.Json;
using Api.Models;
using Api.Services.Catalogue;
using Api.Services.Films;
using Api.Services.TvShows;
using Microsoft.Extensions.Logging;
using RedditPodcastPoster.EntitySearchIndexer.D1Search;
using RedditPodcastPoster.EntitySearchIndexer.Extensions;
using RedditPodcastPoster.EntitySearchIndexer.Services;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.Persistence.Abstractions.Providers;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.PodcastServices.Updaters;
using RedditPodcastPoster.Search.Models;
using RedditPodcastPoster.UrlShortening.Extensions;
using RedditPodcastPoster.UrlShortening.Services;
using RedditPodcastPoster.UrlSubmission.Services;
using RedditPodcastPoster.Models.YouTube;

namespace Api.Services.Episodes;

/// <summary>
/// Undoes an episode-to-catalogue attach (RPP #1876): a YouTube alternate on a news report, TV episode, film or
/// podcast episode, a film trailer, or a TV show trailer. The caller supplies the episode row (the downloader dump).
/// Order, chosen so a crash never loses data and a re-send resumes:
/// <list type="number">
/// <item>Validate and refuse before any write (see <see cref="EpisodeAttachRestoreReason"/>).</item>
/// <item>Save the episode row with <see cref="IRepository{TEntity}.Save"/> (not TryReplace, so homepage counters and the
/// podcast's latest release are re-applied). Skipped when the row already exists (resume).</item>
/// <item>Push the restored episode (the stored row on a resume, else the dump row) and the target as it will be
/// without the proof to Azure search; failure is a 500 with the proof still on the target.</item>
/// <item>Mirror both to D1 and overwrite the short link back to <c>{podcast}/{id}</c> (both best effort).</item>
/// <item>Remove only that episode's alternate (stamped <c>sourceEpisodeId</c>) or trailer (id = episode id) from the
/// target, ETag-guarded, three attempts. This is the commit point and comes last: until it succeeds a re-send
/// re-runs every step above, so a crash never leaves D1 or the short link un-restored behind an AlreadyRestored.</item>
/// </list>
/// An alternate attach also carried the episode's tweet id and Bluesky post onto the target (#1898); the undo gives
/// them back (#1911) in the commit-point write when the tweet's short link is shown to resolve to the restored episode.
/// Service links and subjects an attach merged into the target are reported, never reverted: they are not recorded, and
/// a link the target already held cannot be told from one the merge added.
/// </summary>
public class EpisodeAttachRestoreService(
    IPodcastRepository podcastRepository,
    IEpisodeRepository episodeRepository,
    INewsReportRepository newsReportRepository,
    ITvShowEpisodeRepository tvShowEpisodeRepository,
    IFilmRepository filmRepository,
    ITvShowRepository tvShowRepository,
    IPlayableSearchDocumentSwap searchSwap,
    ID1SearchSyncClient d1SearchSync,
    IShortnerService shortnerService,
    IUrlMembershipLookup urlMembershipLookup,
    IJsonSerializerOptionsProvider jsonSerializerOptionsProvider,
    ILogger<EpisodeAttachRestoreService> logger) : IEpisodeAttachRestoreService
{
    private const int MaxSaveAttempts = 3;

    private enum ProofState
    {
        None,
        Held,
        Mismatch
    }

    private sealed record Loaded(
        Guid Id,
        string? Name,
        bool Removed,
        ProofState Proof,
        IReadOnlyList<string> ServiceKeys,
        IReadOnlyList<string> Subjects,
        Func<IPromotable?, Task<Loaded?>> RemoveProof,
        Func<Podcast?, (IReadOnlyList<EpisodeSearchRecord> Search, D1SearchDocument? D1)> Projected);

    public async Task<EpisodeAttachRestoreResult> RestoreAsync(
        EpisodeAttachRestoreCommand command,
        CancellationToken cancellationToken)
    {
        try
        {
            return await RestoreCore(command, cancellationToken);
        }
        catch (Exception ex)
        {
            logger.LogError(ex,
                "{method}: Failed to undo the attach of episode '{episodeId}' of podcast '{podcastId}'.",
                nameof(RestoreAsync), command.EpisodeId, command.PodcastId);
            return new EpisodeAttachRestoreResult(EpisodeAttachRestoreStatus.Failed, command.EpisodeId);
        }
    }

    private async Task<EpisodeAttachRestoreResult> RestoreCore(
        EpisodeAttachRestoreCommand command,
        CancellationToken cancellationToken)
    {
        var request = command.Request;
        Episode? row;
        try
        {
            row = request.Episode.Deserialize<Episode>(jsonSerializerOptionsProvider.GetJsonSerializerOptions());
        }
        catch (JsonException)
        {
            return BadRequest("The episode could not be read as an episode row");
        }

        if (row is null)
        {
            return BadRequest("The episode could not be read as an episode row");
        }

        if (row.Id != command.EpisodeId || row.PodcastId != command.PodcastId)
        {
            return BadRequest("The episode row's id and podcastId must match the route");
        }

        if (row.Removed)
        {
            return BadRequest("A removed episode row cannot be restored");
        }

        var podcast = await podcastRepository.GetPodcast(command.PodcastId);
        if (podcast is null)
        {
            return new EpisodeAttachRestoreResult(EpisodeAttachRestoreStatus.NotFound, Error: "Podcast not found");
        }

        var rowYouTubeId = YouTubeIdOf(row);
        var loaded = await LoadTarget(request, row, rowYouTubeId);
        if (loaded is null)
        {
            return new EpisodeAttachRestoreResult(
                EpisodeAttachRestoreStatus.NotFound, TargetId: request.TargetId, Error: "Target not found");
        }

        if (loaded.Removed)
        {
            return BadRequest("A removed target cannot be changed", loaded);
        }

        var identity = await IdentityInUse(row.Id);
        if (identity is not null)
        {
            return Conflict(EpisodeAttachRestoreReason.IdentityInUse, identity, loaded);
        }

        var existing = await episodeRepository.GetBy(item => item.Id == row.Id);
        if (loaded.Proof == ProofState.None)
        {
            return existing is not null
                ? Conflict(EpisodeAttachRestoreReason.AlreadyRestored,
                    "The episode already exists and the target holds nothing to undo", loaded)
                : Conflict(EpisodeAttachRestoreReason.NotAttached,
                    "The target holds no alternate or trailer for this episode", loaded);
        }

        if (loaded.Proof == ProofState.Mismatch)
        {
            return Conflict(EpisodeAttachRestoreReason.Mismatch,
                "The target's alternate or trailer is not the supplied episode's", loaded);
        }

        if (!string.IsNullOrWhiteSpace(rowYouTubeId))
        {
            var held = await YouTubeAlternateOwnership.ConflictMessageIfHeld(
                urlMembershipLookup, [rowYouTubeId], [row.Id, loaded.Id], cancellationToken);
            if (held is not null)
            {
                return Conflict(EpisodeAttachRestoreReason.HeldByAnother, held, loaded);
            }
        }

        if (existing is null)
        {
            // Restore, not Save: the row's history comes back with it, and <c>restored</c> is appended (#2194).
            await episodeRepository.Restore(row);
            if (SocialPostState.From(row) is not null)
            {
                // #1898: the dump row carries its own posted / tweeted / Bluesky state, so the restored episode is not
                // posted again. This line records only that fact; whether the target kept or gave back what the attach
                // carried onto it is logged separately (#1911), under the same prefix, once that is decided.
                logger.LogWarning(
                    "UndoAttachPostState: Restored episode '{episodeId}' carries social-post state; target '{targetId}' outcome is logged separately.",
                    row.Id, request.TargetId);
            }
        }

        // Everything idempotent first, from the target as it will be once the proof is gone; removing the proof is the
        // commit point and comes last. A failure or crash before it leaves the proof on the target, so a re-send still
        // sees it and re-runs the whole tail (search, D1, short link). On a resume the stored row is used, not the dump.
        var restored = existing ?? row;
        var targetPodcast = await TargetPodcast(request, loaded, podcast);
        var (projectedSearch, projectedD1) = loaded.Projected(targetPodcast);
        var searchDocs = new List<EpisodeSearchRecord> { new PodcastEpisode(podcast, restored).ToEpisodeSearchRecord() };
        searchDocs.AddRange(projectedSearch);
        if (!await searchSwap.UploadAsync(searchDocs, cancellationToken))
        {
            logger.LogError(
                "{method}: Search push failed restoring episode '{episodeId}'. Episode row kept; re-send to resume.",
                nameof(RestoreCore), row.Id);
            return Failed(row, loaded, null, failureIndexing: true);
        }

        var d1Documents = new List<D1SearchDocument> { D1SearchDocuments.For(podcast, restored) };
        if (projectedD1 is not null)
        {
            d1Documents.Add(projectedD1);
        }

        await CatalogueD1Mirror.UpsertAsync(d1SearchSync, logger, nameof(RestoreCore), d1Documents);
        await RestoreShortLink(podcast, restored);

        // #1911: the tweeted / Bluesky flag stays with the item the tweet's short link resolves to. An alternate attach
        // carried the episode's tweet id and Bluesky post onto the target; now the link is back on the restored
        // episode (which has its own state) the target gives the carried flags back, in the same write that removes
        // the proof. Only an id equal to the episode's is lowered, and only when the link is shown to resolve to the
        // restored episode: an unreadable or still-redirected link keeps the target flagged (it can only suppress a
        // post, never repeat one).
        IPromotable? release = null;
        if (request.AttachKind == EpisodeAttachKind.YouTubeAlternate && SocialPostState.From(restored) is not null)
        {
            var (resolves, reason) = await ShortLinkResolvesTo(podcast, restored);
            if (resolves)
            {
                release = restored;
            }
            else
            {
                logger.LogWarning(
                    "UndoAttachPostState: Target '{targetId}' keeps any state the attach carried onto it from episode '{episodeId}': {reason}.",
                    request.TargetId, row.Id, reason);
            }
        }

        var reverted = await loaded.RemoveProof(release);
        if (reverted is null)
        {
            return Failed(row, loaded, "The target kept changing; send again");
        }

        logger.LogInformation(
            "Undid the {attachKind} attach of episode '{episodeId}' of podcast '{podcastId}' from '{targetId}'.",
            request.AttachKind, row.Id, podcast.Id, reverted.Id);
        return new EpisodeAttachRestoreResult(
            EpisodeAttachRestoreStatus.Accepted,
            row.Id,
            reverted.Id,
            reverted.Name,
            TargetReverted: true,
            UnrevertedTargetLinks: request.AttachKind == EpisodeAttachKind.YouTubeAlternate
                ? UnrevertedLinks(row, reverted)
                : [],
            UnrevertedTargetSubjects: request.AttachKind == EpisodeAttachKind.YouTubeAlternate
                ? row.Subjects.Where(s => reverted.Subjects.Contains(s, StringComparer.OrdinalIgnoreCase)).ToList()
                : []);
    }

    /// <summary>
    /// Whether the episode's short link now points at the episode. This verifies our own restore write (read back, exact
    /// equality with the value <see cref="IShortnerService.Restore"/> writes), not an independent source of truth: false
    /// means the restore did not land, or is not yet visible, and the safe outcome (the target stays flagged) follows.
    /// </summary>
    private async Task<(bool Resolves, string Reason)> ShortLinkResolvesTo(Podcast podcast, Episode episode)
    {
        try
        {
            var record = await shortnerService.Read(episode.Id.ToBase64());
            if (record is null)
            {
                return (false, "the short link could not be read (no record)");
            }

            return string.Equals(record.Value, ShortnerEpisodePath.For(new PodcastEpisode(podcast, episode)),
                StringComparison.Ordinal)
                ? (true, "")
                : (false, "the short link still points elsewhere (not the restored episode)");
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex,
                "{method}: Could not read the short link of episode '{episodeId}'.",
                nameof(ShortLinkResolvesTo), episode.Id);
            return (false, "the short link could not be read (error)");
        }
    }

    /// <summary>Gives back the carried tweet id / Bluesky post and logs the outcome, kept or released, with its reason.</summary>
    private void ReleaseCarriedState(IPromotable source, IPromotable target, Guid targetId, Guid episodeId)
    {
        if (PostStateCarry.Release(source, target))
        {
            logger.LogWarning(
                "UndoAttachPostState: Target '{targetId}' gave back the tweet / Bluesky post it took from episode '{episodeId}'; the short link resolves to the restored episode.",
                targetId, episodeId);
            return;
        }

        var reason = string.IsNullOrWhiteSpace(source.TweetPost) && string.IsNullOrWhiteSpace(source.BlueskyPost)
            ? "the restored episode has no tweet id or Bluesky post id (legacy flags only)"
            : "the target holds no tweet id or Bluesky post id equal to the episode's";
        logger.LogWarning(
            "UndoAttachPostState: Target '{targetId}' keeps its post state after the undo of episode '{episodeId}': {reason}.",
            targetId, episodeId, reason);
    }
    private static IReadOnlyList<string> UnrevertedLinks(Episode row, Loaded target) =>
        (row.Services ?? [])
        .Where(pair => pair.Value?.Url is not null && pair.Key != ServiceKeys.YouTube)
        .Select(pair => pair.Key)
        .Where(key => target.ServiceKeys.Contains(key, StringComparer.OrdinalIgnoreCase))
        .OrderBy(key => key, StringComparer.Ordinal)
        .ToList();

    private async Task<Podcast?> TargetPodcast(EpisodeAttachRestoreRequest request, Loaded target, Podcast fallback)
    {
        if (request.TargetKind != EpisodeAttachTargetKind.Episode)
        {
            return null;
        }

        var found = await episodeRepository.GetBy(item => item.Id == target.Id);
        return found is null ? fallback : await podcastRepository.GetPodcast(found.PodcastId) ?? fallback;
    }

    private async Task<string?> IdentityInUse(Guid episodeId)
    {
        if (await tvShowEpisodeRepository.GetBy(item => item.Id == episodeId) is not null)
        {
            return "The episode id is already a TV episode (a move, not an attach)";
        }

        if (await filmRepository.GetFilm(episodeId) is not null)
        {
            return "The episode id is already a film (a move, not an attach)";
        }

        if (await newsReportRepository.GetBy(item => item.Id == episodeId) is not null)
        {
            return "The episode id is already a news report (a move, not an attach)";
        }

        return null;
    }

    private static string? YouTubeIdOf(Episode episode)
    {
        if (!string.IsNullOrWhiteSpace(episode.Ids?.YouTube))
        {
            return episode.Ids.YouTube;
        }

        return episode.Services is not null &&
               episode.Services.TryGetValue(ServiceKeys.YouTube, out var link) &&
               link?.Url is not null
            ? YouTubeIdResolver.Extract(link.Url)
            : null;
    }

    private async Task<Loaded?> LoadTarget(EpisodeAttachRestoreRequest request, Episode row, string? rowYouTubeId)
    {
        switch (request.AttachKind)
        {
            case EpisodeAttachKind.FilmTrailer:
                return await LoadFilm(request.TargetId, row, rowYouTubeId, trailer: true);
            case EpisodeAttachKind.TvShowTrailer:
                return await LoadTvShow(request.TargetId, row);
        }

        return request.TargetKind switch
        {
            EpisodeAttachTargetKind.Film => await LoadFilm(request.TargetId, row, rowYouTubeId, trailer: false),
            EpisodeAttachTargetKind.NewsReport => await LoadPlayable(
                async () =>
                {
                    var found = await newsReportRepository.GetBy(item => item.Id == request.TargetId);
                    return found is null
                        ? null
                        : await newsReportRepository.GetNewsReportWithETag(found.NewsOrganisationId, found.Id);
                },
                (item, etag) => newsReportRepository.TryReplace(item, etag),
                (item, _) => ([CataloguePlayableSearchDocument.For(item)], D1SearchDocuments.For(item)),
                item => item.Id, item => item.Title, row, rowYouTubeId),
            EpisodeAttachTargetKind.TvShowEpisode => await LoadPlayable(
                async () =>
                {
                    var found = await tvShowEpisodeRepository.GetBy(item => item.Id == request.TargetId);
                    return found is null
                        ? null
                        : await tvShowEpisodeRepository.GetTvShowEpisodeWithETag(found.TvShowId, found.Id);
                },
                (item, etag) => tvShowEpisodeRepository.TryReplace(item, etag),
                (item, _) => ([CataloguePlayableSearchDocument.For(item)], D1SearchDocuments.For(item)),
                item => item.Id, item => item.Title, row, rowYouTubeId),
            EpisodeAttachTargetKind.Episode => await LoadPlayable(
                async () =>
                {
                    var found = await episodeRepository.GetBy(item => item.Id == request.TargetId);
                    return found is null
                        ? null
                        : await episodeRepository.GetEpisodeWithETag(found.PodcastId, found.Id);
                },
                (item, etag) => episodeRepository.TryReplace(item, etag),
                (item, targetPodcast) => targetPodcast is null
                    ? ([], null)
                    : ([new PodcastEpisode(targetPodcast, item).ToEpisodeSearchRecord()],
                        D1SearchDocuments.For(targetPodcast, item)),
                item => item.Id, item => item.Title, row, rowYouTubeId),
            _ => null
        };
    }

    private async Task<Loaded?> LoadPlayable<T>(
        Func<Task<ETagged<T>?>> read,
        Func<T, string, Task<bool>> tryReplace,
        Func<T, Podcast?, (IReadOnlyList<EpisodeSearchRecord>, D1SearchDocument?)> documents,
        Func<T, Guid> idOf,
        Func<T, string?> nameOf,
        Episode row,
        string? rowYouTubeId)
        where T : class, IPlayable
    {
        var first = await read();
        if (first is null)
        {
            return null;
        }

        Loaded Make(T item) => new(
            idOf(item),
            nameOf(item),
            item.IsRemoved(),
            AlternateProof(item.AdditionalYouTube, row.Id, rowYouTubeId),
            ServiceKeysOf(item.Services),
            item.Subjects.ToList(),
            Remove,
            podcast =>
            {
                var projected = System.Text.Json.JsonSerializer.Deserialize<T>(
                    System.Text.Json.JsonSerializer.Serialize(item))!;
                projected.AdditionalYouTube = RemoveAlternates(projected.AdditionalYouTube, row.Id, rowYouTubeId);
                return documents(projected, podcast);
            });

        async Task<Loaded?> Remove(IPromotable? release)
        {
            for (var attempt = 1; attempt <= MaxSaveAttempts; attempt++)
            {
                var version = await read();
                if (version is null)
                {
                    return null;
                }

                var item = version.Item;
                if (AlternateProof(item.AdditionalYouTube, row.Id, rowYouTubeId) != ProofState.Held)
                {
                    return Make(item);
                }

                item.AdditionalYouTube = RemoveAlternates(item.AdditionalYouTube, row.Id, rowYouTubeId);
                if (release is not null && item is IPromotable promotable)
                {
                    ReleaseCarriedState(release, promotable, idOf(item), row.Id);
                }

                if (item is ICatalogueYouTubeItem catalogue)
                {
                    EpisodeServicePresence.SyncCatalogueYouTubeIdFromUrl(catalogue);
                }

                if (await tryReplace(item, version.ETag))
                {
                    return Make(item);
                }
            }

            return null;
        }

        return Make(first.Item);
    }

    private async Task<Loaded?> LoadFilm(Guid filmId, Episode row, string? rowYouTubeId, bool trailer)
    {
        var film = await filmRepository.GetFilm(filmId);
        if (film is null)
        {
            return null;
        }

        var trailerUrl = FilmTrailerFactory.From(row, null)?.Url;

        ProofState ProofOf(RedditPodcastPoster.Models.Films.Film item) => trailer
            ? TrailerProof(item.Trailers?.FirstOrDefault(t => t.Id == row.Id)?.Url, item.HasTrailer(row.Id), trailerUrl)
            : AlternateProof(item.AdditionalYouTube, row.Id, rowYouTubeId);

        Loaded Make(RedditPodcastPoster.Models.Films.Film item) => new(
            item.Id,
            item.Name,
            item.IsRemoved(),
            ProofOf(item),
            ServiceKeysOf(item.Services),
            item.Subjects.ToList(),
            Remove,
            _ =>
            {
                var projected = System.Text.Json.JsonSerializer.Deserialize<RedditPodcastPoster.Models.Films.Film>(
                    System.Text.Json.JsonSerializer.Serialize(item))!;
                StripProof(projected);
                return ([CataloguePlayableSearchDocument.For(projected)], D1SearchDocuments.For(projected));
            });

        void StripProof(RedditPodcastPoster.Models.Films.Film item)
        {
            if (trailer)
            {
                var remaining = item.Trailers!.Where(t => t.Id != row.Id).ToList();
                item.Trailers = remaining.Count > 0 ? remaining : null;
            }
            else
            {
                item.AdditionalYouTube = RemoveAlternates(item.AdditionalYouTube, row.Id, rowYouTubeId);
                EpisodeServicePresence.SyncCatalogueYouTubeIdFromUrl(item);
            }
        }

        async Task<Loaded?> Remove(IPromotable? release)
        {
            var updated = await filmRepository.Update(filmId, item =>
            {
                if (ProofOf(item) != ProofState.Held)
                {
                    return false;
                }

                StripProof(item);
                if (!trailer && release is not null)
                {
                    ReleaseCarriedState(release, item, item.Id, row.Id);
                }

                return true;
            });
            return updated is null ? null : Make(updated);
        }

        return Make(film);
    }

    private async Task<Loaded?> LoadTvShow(Guid showId, Episode row)
    {
        var show = (await tvShowRepository.GetTvShowForUpdate(showId))?.TvShow;
        if (show is null)
        {
            return null;
        }

        var trailerUrl = TvShowTrailerFactory.From(row, null)?.Url;

        ProofState ProofOf(RedditPodcastPoster.Models.TvShows.TvShow item) =>
            TrailerProof(item.Trailers?.FirstOrDefault(t => t.Id == row.Id)?.Url, item.HasTrailer(row.Id), trailerUrl);

        Loaded Make(RedditPodcastPoster.Models.TvShows.TvShow item) => new(
            item.Id,
            item.Name,
            item.Removed == true,
            ProofOf(item),
            [],
            [],
            Remove,
            _ => ([], null));

        async Task<Loaded?> Remove(IPromotable? _)
        {
            var updated = await tvShowRepository.Update(showId, item =>
            {
                if (ProofOf(item) != ProofState.Held)
                {
                    return false;
                }

                var remaining = item.Trailers!.Where(t => t.Id != row.Id).ToList();
                item.Trailers = remaining.Count > 0 ? remaining : null;
                return true;
            });
            return updated is null ? null : Make(updated);
        }

        return Make(show);
    }

    private static ProofState TrailerProof(Uri? heldUrl, bool held, Uri? rowUrl)
    {
        if (!held)
        {
            return ProofState.None;
        }

        return rowUrl is not null && heldUrl is not null && heldUrl == rowUrl ? ProofState.Held : ProofState.Mismatch;
    }

    /// <summary>
    /// The alternate this episode's attach added: stamped with this episode's id. An alternate with the same YouTube id
    /// but another or no source (episode B sharing episode A's video, a curator-added alternate) is not this attach's
    /// and is never matched, so it is never removed (a no-op attach leaves no mark: NotAttached).
    /// </summary>
    private static YouTubeAlternate? FindAlternate(IEnumerable<YouTubeAlternate>? alternates, Guid episodeId) =>
        alternates?.FirstOrDefault(a => a.SourceEpisodeId == episodeId);

    private static ProofState AlternateProof(
        IEnumerable<YouTubeAlternate>? alternates, Guid episodeId, string? rowYouTubeId)
    {
        var entry = FindAlternate(alternates, episodeId);
        if (entry is null)
        {
            return ProofState.None;
        }

        return string.Equals(entry.YouTubeId, rowYouTubeId, StringComparison.Ordinal)
            ? ProofState.Held
            : ProofState.Mismatch;
    }

    /// <summary>Drops only the one entry that proves the attach; every other alternate stays.</summary>
    private static List<YouTubeAlternate>? RemoveAlternates(
        List<YouTubeAlternate>? alternates, Guid episodeId, string? rowYouTubeId)
    {
        var entry = FindAlternate(alternates, episodeId);
        return YouTubeAlternates.OrNull(alternates?.Where(a => !ReferenceEquals(a, entry)).ToList());
    }

    private static IReadOnlyList<string> ServiceKeysOf(Dictionary<string, RedditPodcastPoster.Models.Services.ServiceLink>? services) =>
        services?.Where(pair => pair.Value?.Url is not null).Select(pair => pair.Key).ToList() ?? [];

    private async Task RestoreShortLink(Podcast podcast, Episode episode)
    {
        try
        {
            var result = await shortnerService.Restore(new PodcastEpisode(podcast, episode));
            if (!result.Success)
            {
                logger.LogWarning(
                    "{method}: Short link for episode '{episodeId}' was not restored.",
                    nameof(RestoreShortLink), episode.Id);
            }
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "{method}: Short-link restore failed for episode '{episodeId}'.",
                nameof(RestoreShortLink), episode.Id);
        }
    }

    private static EpisodeAttachRestoreResult BadRequest(string error, Loaded? target = null) =>
        new(EpisodeAttachRestoreStatus.BadRequest, TargetId: target?.Id, Name: target?.Name, Error: error);

    private static EpisodeAttachRestoreResult Conflict(
        EpisodeAttachRestoreReason reason, string error, Loaded target) =>
        new(EpisodeAttachRestoreStatus.Conflict, TargetId: target.Id, Name: target.Name, Error: error, Reason: reason);

    private static EpisodeAttachRestoreResult Failed(
        Episode row, Loaded target, string? error, bool failureIndexing = false) =>
        new(EpisodeAttachRestoreStatus.Failed, row.Id, target.Id, target.Name, error,
            FailureIndexing: failureIndexing);
}
