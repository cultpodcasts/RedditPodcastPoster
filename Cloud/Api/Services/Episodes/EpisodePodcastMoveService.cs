using RedditPodcastPoster.Models.Catalogue;
using Api.Models;
using Microsoft.Extensions.Logging;
using RedditPodcastPoster.EntitySearchIndexer.D1Search;
using RedditPodcastPoster.EntitySearchIndexer.Extensions;
using RedditPodcastPoster.EntitySearchIndexer.Services;
using RedditPodcastPoster.Models.ContentKinds;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.UrlShortening.Extensions;
using RedditPodcastPoster.UrlShortening.Services;
using RedditPodcastPoster.UrlSubmission.Services;

namespace Api.Services.Episodes;

/// <summary>
/// Admin move of one podcast episode into another podcast (same episode id / shortId). Order:
/// <list type="number">
/// <item>Resolve the target podcast (id or unique name).</item>
/// <item><see cref="Episode.SetPodcastProperties"/> then <c>Save</c> under the target partition.</item>
/// <item>Upload the search document with the new series name. On failure the source row is kept when still present
/// and the request is Failed with <c>failureIndexing</c>; re-send resumes.</item>
/// <item>Delete the source partition row.</item>
/// <item>Rewrite the short-link KV value to the new podcast path (best effort).</item>
/// </list>
/// Neither podcast's YouTube / Spotify / Apple show ids or FileKey are changed. Re-sending after a completed move
/// (episode already under the target) is Accepted again.
/// </summary>
public class EpisodePodcastMoveService(
    IPodcastRepository podcastRepository,
    IEpisodeRepository episodeRepository,
    IPlayableSearchDocumentSwap searchSwap,
    ID1SearchSyncClient d1SearchSync,
    IShortnerService shortnerService,
    ILogger<EpisodePodcastMoveService> logger) : IEpisodePodcastMoveService
{
    /// <summary>
    /// D1 mirror of the Azure upload (#1707), run only after that upload succeeded. It uses <see cref="CancellationToken.None"/>
    /// so a cancelled request cannot stop the move before the source-row delete; the client bounds each send itself. It
    /// never throws: a failed D1 push is logged here at Error with its failure count, the client's failure records are
    /// kept in the result (persisting and retrying them is #1709), and the move outcome is unchanged.
    /// </summary>
    private async Task PushD1Async(Podcast target, Episode episode)
    {
        try
        {
            var result = await d1SearchSync.UpsertDocuments([D1SearchDocuments.For(target, episode)], CancellationToken.None);
            if (!result.Succeeded)
            {
                logger.LogError(
                    "{method}: D1 search sync failed for episode '{episodeId}' ({failures} failure(s)); the move is unaffected. " +
                    "Retry is tracked in #1709.",
                    nameof(MoveAsync), episode.Id, result.Failures.Count);
            }
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "{method}: D1 search sync failed for episode '{episodeId}'; the move is unaffected.",
                nameof(MoveAsync), episode.Id);
        }
    }

    public async Task<EpisodePodcastMoveResult> MoveAsync(
        EpisodePodcastMoveCommand command,
        CancellationToken cancellationToken)
    {
        try
        {
            if (ValidateTarget(command.Request) is { } invalid)
            {
                return invalid;
            }

            var sourcePodcast = await podcastRepository.GetPodcast(command.PodcastId);
            if (sourcePodcast is null)
            {
                return new EpisodePodcastMoveResult(EpisodePodcastMoveStatus.NotFound, Error: "Podcast not found");
            }

            var (target, resolveError) = await ResolveTargetAsync(command, cancellationToken);
            if (resolveError is not null)
            {
                return resolveError;
            }

            if (target!.Id == command.PodcastId)
            {
                return new EpisodePodcastMoveResult(
                    EpisodePodcastMoveStatus.BadRequest,
                    Error: "The episode is already in that podcast");
            }

            if (target.IsRemoved())
            {
                return new EpisodePodcastMoveResult(
                    EpisodePodcastMoveStatus.BadRequest,
                    target.Id,
                    target.Name,
                    Error: "A removed podcast cannot take an episode");
            }

            var sourceEpisode = await episodeRepository.GetEpisode(command.PodcastId, command.EpisodeId);
            var targetEpisode = await episodeRepository.GetEpisode(target.Id, command.EpisodeId);

            if (sourceEpisode is null)
            {
                if (targetEpisode is null)
                {
                    return new EpisodePodcastMoveResult(
                        EpisodePodcastMoveStatus.NotFound, Error: "Episode not found");
                }

                logger.LogInformation(
                    "{method}: Episode '{episodeId}' was already moved to podcast '{podcastId}'; accepting the re-send.",
                    nameof(MoveAsync), command.EpisodeId, target.Id);
                // Lost-202 / re-send after a completed move: still heal the short-link KV (best effort), because a
                // prior Redirect failure leaves the tweeted link pointing at the old podcast path.
                await RewriteShortLink(target, targetEpisode);
                return Accepted(target, targetEpisode);
            }

            if (sourceEpisode.Removed)
            {
                return new EpisodePodcastMoveResult(
                    EpisodePodcastMoveStatus.BadRequest,
                    Error: "A removed episode cannot be moved to another podcast");
            }

            if (sourceEpisode.IsHeldForApproval())
            {
                return new EpisodePodcastMoveResult(
                    EpisodePodcastMoveStatus.BadRequest,
                    Error: "An episode held for approval cannot be moved to another podcast");
            }

            Episode episode;
            if (targetEpisode is not null)
            {
                logger.LogWarning(
                    "{method}: Episode '{episodeId}' already exists under target podcast '{podcastId}'; resuming the move.",
                    nameof(MoveAsync), command.EpisodeId, target.Id);
                episode = targetEpisode;
            }
            else
            {
                episode = sourceEpisode;
                PlayableAuditCarry.Carry(episode, episode);
                episode.SetPodcastProperties(target);
                await episodeRepository.Save(episode);
            }

            var documents = new[]
            {
                new PodcastEpisode(target, episode).ToEpisodeSearchRecord(includeUnifiedPlayableFields: true)
            };
            if (!await searchSwap.UploadAsync(documents, cancellationToken))
            {
                logger.LogError(
                    "{method}: Search upload failed for episode '{episodeId}' under podcast '{podcastId}'. Source row kept; re-send to resume.",
                    nameof(MoveAsync), episode.Id, target.Id);
                return new EpisodePodcastMoveResult(
                    EpisodePodcastMoveStatus.Failed,
                    target.Id,
                    target.Name,
                    episode.Id,
                    SitePath(target, episode),
                    FailureIndexing: true);
            }

            await PushD1Async(target, episode);

            if (await episodeRepository.GetEpisode(command.PodcastId, command.EpisodeId) is not null)
            {
                await episodeRepository.Delete(command.PodcastId, command.EpisodeId);
            }

            logger.LogInformation(
                "Moved episode '{episodeId}' from podcast '{sourcePodcastId}' to podcast '{targetPodcastId}' ('{targetName}').",
                episode.Id, command.PodcastId, target.Id, target.Name);

            await RewriteShortLink(target, episode);
            return Accepted(target, episode);
        }
        catch (Exception ex)
        {
            logger.LogError(ex,
                "{method}: Failed to move episode '{episodeId}' of podcast '{podcastId}' to another podcast.",
                nameof(MoveAsync), command.EpisodeId, command.PodcastId);
            return new EpisodePodcastMoveResult(EpisodePodcastMoveStatus.Failed);
        }
    }

    private static EpisodePodcastMoveResult? ValidateTarget(EpisodePodcastMoveRequest request)
    {
        var hasId = request.TargetPodcastId is { } id && id != Guid.Empty;
        var hasName = !string.IsNullOrWhiteSpace(request.TargetPodcastName);
        if (hasId == hasName)
        {
            return new EpisodePodcastMoveResult(
                EpisodePodcastMoveStatus.BadRequest,
                Error: "Send exactly one of targetPodcastId or targetPodcastName");
        }

        if (hasName && request.TargetPodcastName!.Contains('/'))
        {
            return new EpisodePodcastMoveResult(
                EpisodePodcastMoveStatus.BadRequest,
                Error: "A podcast name cannot contain '/'");
        }

        return null;
    }

    private async Task<(Podcast? Target, EpisodePodcastMoveResult? Error)> ResolveTargetAsync(
        EpisodePodcastMoveCommand command,
        CancellationToken cancellationToken)
    {
        if (command.Request.TargetPodcastId is { } targetId && targetId != Guid.Empty)
        {
            var byId = await podcastRepository.GetPodcast(targetId);
            return byId is null
                ? (null, new EpisodePodcastMoveResult(EpisodePodcastMoveStatus.NotFound, Error: "Target podcast not found"))
                : (byId, null);
        }

        var name = command.Request.TargetPodcastName!.Trim();
        var matches = await PodcastNameAttachLookup.FindByName(podcastRepository, name, cancellationToken);
        if (matches.Count > 1)
        {
            logger.LogError("{method}: {count} podcasts are named '{name}'.", nameof(ResolveTargetAsync), matches.Count, name);
            return (null, new EpisodePodcastMoveResult(
                EpisodePodcastMoveStatus.Conflict,
                Error: "Several podcasts have this name. Pick the podcast by id"));
        }

        if (matches.Count == 0)
        {
            return (null, new EpisodePodcastMoveResult(
                EpisodePodcastMoveStatus.NotFound, Error: "Target podcast not found"));
        }

        return (matches[0], null);
    }

    private static EpisodePodcastMoveResult Accepted(Podcast target, Episode episode) =>
        new(
            EpisodePodcastMoveStatus.Accepted,
            target.Id,
            target.Name,
            episode.Id,
            SitePath(target, episode));

    private static string SitePath(Podcast target, Episode episode) =>
        CatalogueShortId.PlayablePath(target.Name.Trim(), episode.Id, ContentKind.Episode);

    private async Task RewriteShortLink(Podcast target, Episode episode)
    {
        try
        {
            var path = SitePath(target, episode);
            var result = await shortnerService.Redirect(new PodcastEpisode(target, episode), path);
            if (!result.Success)
            {
                logger.LogWarning(
                    "{method}: Short link for episode '{episodeId}' was not rewritten to '{path}'.",
                    nameof(RewriteShortLink), episode.Id, path);
            }
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "{method}: Short-link rewrite failed for moved episode '{episodeId}'.",
                nameof(RewriteShortLink), episode.Id);
        }
    }
}
