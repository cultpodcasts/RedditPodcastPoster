namespace Api.Models;

public sealed record KeepAsPodcastCommand(Guid PodcastId, Guid EpisodeId, bool Keep);
