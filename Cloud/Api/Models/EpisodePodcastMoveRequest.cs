namespace Api.Models;

/// <summary>
/// Body for POST episode/{podcastId}/{episodeId}/podcast. Exactly one of
/// <see cref="TargetPodcastId"/> or <see cref="TargetPodcastName"/> is required.
/// </summary>
public class EpisodePodcastMoveRequest
{
    public Guid? TargetPodcastId { get; set; }

    public string? TargetPodcastName { get; set; }
}
