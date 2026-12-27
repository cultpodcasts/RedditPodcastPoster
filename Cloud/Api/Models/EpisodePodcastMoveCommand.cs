namespace Api.Models;

public record EpisodePodcastMoveCommand(Guid PodcastId, Guid EpisodeId, EpisodePodcastMoveRequest Request);
