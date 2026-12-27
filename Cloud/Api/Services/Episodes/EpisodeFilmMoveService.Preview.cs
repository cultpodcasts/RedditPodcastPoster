using Api.Models;
using Api.Services.Catalogue;
using Microsoft.Extensions.Logging;
using RedditPodcastPoster.Catalogue.Authority;
using RedditPodcastPoster.Catalogue.Identity;
using RedditPodcastPoster.EntitySearchIndexer.D1Search;
using RedditPodcastPoster.EntitySearchIndexer.Extensions;
using RedditPodcastPoster.EntitySearchIndexer.Services;
using RedditPodcastPoster.Models.Cosmos;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Models.Films;
using RedditPodcastPoster.Persistence.Abstractions.FileKeys;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.PodcastServices.Updaters;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.Models.Services;
using RedditPodcastPoster.Models.YouTube;
using RedditPodcastPoster.UrlShortening.Extensions;
using RedditPodcastPoster.UrlShortening.Services;
using RedditPodcastPoster.UrlSubmission.Services;
using Api.Dtos;

using EpisodeFilmMoveRequest = Api.Models.EpisodeFilmMoveRequest;

namespace Api.Services.Episodes;

public partial class EpisodeFilmMoveService
{
    public async Task<PlayableMovePreviewResponse?> PreviewAsync(
        EpisodeFilmMoveCommand command,
        CancellationToken cancellationToken)
    {
        try
        {
            var podcast = await podcastRepository.GetPodcast(command.PodcastId);
            if (podcast is null)
            {
                return FilmMovePreview.Refused("Podcast not found");
            }

            var episode = await episodeRepository.GetEpisode(command.PodcastId, command.EpisodeId);
            var existingFilmId = command.Request.FilmId is { } id && id != Guid.Empty ? id : (Guid?)null;
            if (episode is null)
            {
                var moved = existingFilmId is null ? await filmRepository.GetFilm(command.EpisodeId) : null;
                return moved is null
                    ? FilmMovePreview.Refused("Episode not found")
                    : new PlayableMovePreviewResponse
                    {
                        WouldBeAccepted = true, TargetId = moved.Id, TargetName = moved.Name
                    };
            }

            if (episode.Removed)
            {
                return FilmMovePreview.Refused("A removed episode cannot be moved to a film");
            }

            if (episode.IsHeldForApproval())
            {
                return FilmMovePreview.Refused("An episode held for approval cannot be moved to a film");
            }

            // Id-derived urls only: the write also asks each platform for the url, which spends quota.
            EpisodeServicePresence.EnsureServiceUrlsFromIds(episode, podcast.AppleId);
            var source = ServiceLinkMap.CloneWithoutNulls(episode.Services) ?? new Dictionary<string, ServiceLink>();
            return existingFilmId is { } filmId
                ? await PreviewMerge(episode, source, filmId, cancellationToken)
                : await PreviewNewFilm(episode, source, command.Request, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "{method}: Failed to preview moving episode '{episodeId}' to a film.",
                nameof(PreviewAsync), command.EpisodeId);
            return null;
        }
    }

    private async Task<PlayableMovePreviewResponse> PreviewNewFilm(
        Episode episode,
        Dictionary<string, ServiceLink> source,
        EpisodeFilmMoveRequest request,
        CancellationToken cancellationToken)
    {
        var film = await filmRepository.GetFilm(episode.Id);
        var name = film?.Name;
        if (film is null)
        {
            var (stop, newName, _) = await FilmMoveTarget.PrepareNewFilm(
                episode.Title, episode.Release, request, filmRepository, identityEnricher, nameRedirectGuard, logger,
                cancellationToken, episode.Length);
            if (stop is not null)
            {
                return FilmMovePreview.Stopped(stop);
            }

            name = newName;
        }

        return new PlayableMovePreviewResponse
        {
            WouldBeAccepted = true,
            CreatesTarget = film is null,
            TargetId = episode.Id,
            TargetName = name,
            AddedServices = source.Keys.ToArray(),
            AddedSubjects = episode.Subjects.ToArray()
        };
    }

    private async Task<PlayableMovePreviewResponse> PreviewMerge(
        Episode episode,
        Dictionary<string, ServiceLink> source,
        Guid filmId,
        CancellationToken cancellationToken)
    {
        if (filmId == episode.Id)
        {
            return FilmMovePreview.Refused(
                "This film was made from this episode; send Move to film without filmId to finish that move");
        }

        if (!source.Values.Any(link => link.Url is not null))
        {
            return FilmMovePreview.Refused("The episode has no links to add to the film");
        }

        var film = await filmRepository.GetFilm(filmId);
        if (film is null)
        {
            return FilmMovePreview.Refused("Film not found");
        }

        if (film.IsRemoved())
        {
            return FilmMovePreview.Refused("A removed film cannot take an episode's links", film.Id, film.Name);
        }

        var plan = ServiceLinkMerge.Plan(film.Services, source, film.AdditionalYouTube);
        if (plan.HasConflicts)
        {
            var conflict = plan.Conflicts[0];
            return FilmMovePreview.Refused(
                $"Film '{film.Name}' already has a different {conflict.Service} link ({conflict.TargetUrl}). " +
                "A film holds one link for this service.", film.Id, film.Name);
        }

        var held = await YouTubeAlternateOwnership.ConflictMessageIfHeld(
            urlMembershipLookup,
            YouTubeAlternateOwnership.YouTubeIdsToCheckForMerge(film, source),
            [film.Id, episode.Id],
            cancellationToken);
        if (held is not null)
        {
            return FilmMovePreview.Refused(held, film.Id, film.Name);
        }

        return new PlayableMovePreviewResponse
        {
            WouldBeAccepted = true,
            TargetId = film.Id,
            TargetName = film.Name,
            AddedServices = plan.ToAdd.Keys.ToArray(),
            AddedYouTubeAlternates = plan.YouTubeAlternatesToAdd.Count,
            AddedSubjects = episode.Subjects
                .Where(subject => !film.Subjects.Contains(subject, StringComparer.OrdinalIgnoreCase) &&
                                  !film.RemovedSubjects.Contains(subject, StringComparer.OrdinalIgnoreCase))
                .ToArray()
        };
    }
}
