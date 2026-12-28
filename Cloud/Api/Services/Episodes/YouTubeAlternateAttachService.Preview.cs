using Api.Models;
using Api.Services.Catalogue;
using Microsoft.Extensions.Logging;
using RedditPodcastPoster.EntitySearchIndexer.D1Search;
using RedditPodcastPoster.EntitySearchIndexer.Extensions;
using RedditPodcastPoster.EntitySearchIndexer.Services;
using RedditPodcastPoster.Models.ContentKinds;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.News;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.Models.Services;
using RedditPodcastPoster.Models.TvShows;
using RedditPodcastPoster.Models.YouTube;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.PodcastServices.Updaters;
using RedditPodcastPoster.Search.Models;
using RedditPodcastPoster.UrlShortening.Extensions;
using RedditPodcastPoster.UrlShortening.Services;
using RedditPodcastPoster.UrlSubmission.Services;
using Api.Dtos;
using RedditPodcastPoster.Models.Catalogue;

using EpisodeFilmMoveRequest = Api.Models.EpisodeFilmMoveRequest;

namespace Api.Services.Episodes;

public partial class YouTubeAlternateAttachService
{
    public async Task<PlayableMovePreviewResponse?> PreviewAsync(
        EpisodeYouTubeAlternateAttachCommand command,
        CancellationToken cancellationToken)
    {
        try
        {
            var targetId = command.Request.TargetId;
            if (command.Request.TargetKind == ContentKind.Film)
            {
                return await episodeFilmMoveService.PreviewAsync(
                    new EpisodeFilmMoveCommand(
                        command.PodcastId, command.EpisodeId, new EpisodeFilmMoveRequest { FilmId = targetId }),
                    cancellationToken);
            }

            var podcast = await podcastRepository.GetPodcast(command.PodcastId);
            var episode = podcast is null
                ? null
                : await episodeRepository.GetEpisode(command.PodcastId, command.EpisodeId);
            if (podcast is null || episode is null)
            {
                return FilmMovePreview.Refused("Podcast or episode not found");
            }

            if (SourceRefusal(episode, targetId) is { } refusedSource)
            {
                return FilmMovePreview.Refused(refusedSource);
            }

            // Id-derived urls only: the write also asks each platform for the url, which spends quota.
            EpisodeServicePresence.EnsureServiceUrlsFromIds(episode, podcast.AppleId);
            var source = ServiceLinkMap.CloneWithoutNulls(episode.Services) ?? new Dictionary<string, ServiceLink>();
            if (string.IsNullOrWhiteSpace(YouTubeIdOf(episode, source)))
            {
                return FilmMovePreview.Refused("The episode has no YouTube upload to attach");
            }

            (IPlayable? Target, string? Name, bool Removed) found = command.Request.TargetKind switch
            {
                ContentKind.NewsReport => await newsReportRepository.GetBy(item => item.Id == targetId) is { } report
                    ? (report, report.Title, report.IsRemoved())
                    : default,
                ContentKind.TvShowEpisode =>
                    await tvShowEpisodeRepository.GetBy(item => item.Id == targetId) is { } tvEpisode
                        ? (tvEpisode, tvEpisode.Title, tvEpisode.IsRemoved())
                        : default,
                ContentKind.Episode => await episodeRepository.GetBy(item => item.Id == targetId) is { } other
                    ? (other, other.Title, other.Removed)
                    : default,
                _ => default
            };
            if (found.Target is not { } target)
            {
                return FilmMovePreview.Refused("Target not found");
            }

            if (found.Removed)
            {
                return FilmMovePreview.Refused(
                    "A removed item cannot take an episode's links", targetId, found.Name);
            }

            if (await YouTubeHeldByAnother(target, source, episode.Id, found.Name, cancellationToken) is { } held)
            {
                return FilmMovePreview.Refused(held.Error!, targetId, found.Name);
            }

            // Planned before the merge runs on the in-memory copy, which is never saved.
            var plan = ServiceLinkMerge.Plan(target.Services, source, target.AdditionalYouTube);
            var subjects = target.Subjects.ToList();
            ApplyMerge(target, found.Name, source, episode, podcast, out var conflict);
            if (conflict is not null)
            {
                return FilmMovePreview.Refused(conflict.Error!, targetId, found.Name);
            }

            return new PlayableMovePreviewResponse
            {
                WouldBeAccepted = true,
                TargetId = targetId,
                TargetName = found.Name,
                AddedServices = plan.ToAdd.Keys.ToArray(),
                AddedYouTubeAlternates = plan.YouTubeAlternatesToAdd.Count,
                AddedSubjects = target.Subjects.Except(subjects).ToArray()
            };
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "{method}: Failed to preview attaching episode '{episodeId}' as a YouTube alternate.",
                nameof(PreviewAsync), command.EpisodeId);
            return null;
        }
    }
}
