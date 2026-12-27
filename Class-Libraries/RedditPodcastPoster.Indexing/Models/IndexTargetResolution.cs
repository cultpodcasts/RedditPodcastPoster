namespace RedditPodcastPoster.Indexing.Models;

/// <summary>
/// Which podcast an on-demand index of a name acts on: <see cref="PodcastId"/>, or the <see cref="Failure"/> that says why
/// it cannot (<c>NotFound</c>, or <c>NotPerformed</c> when the name is ambiguous or no match can be auto-indexed).
/// </summary>
public record IndexTargetResolution(IndexStatus? Failure, Guid? PodcastId = null);
