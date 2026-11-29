namespace Api.Models;

public record EpisodeMergeCommand(Guid PodcastId, Guid TargetEpisodeId, EpisodeMergeRequest Request);
