namespace Api.Models;

/// <summary>Body of POST episode/{podcastId}/{episodeId}/merge (RPP #1471).</summary>
public class EpisodeMergeRequest
{
    /// <summary>Episode ids in the same podcast to merge into the target (path episode id).</summary>
    public IReadOnlyList<Guid> SourceEpisodeIds { get; init; } = [];
}
