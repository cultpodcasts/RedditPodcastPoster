namespace RedditPodcastPoster.ContentPublisher.Models;

/// <summary>
/// Cosmos projection of the episode fields that decide whether its podcast has anything to show.
/// </summary>
public sealed class SearchSuggestionEpisodeRow
{
    public Guid PodcastId { get; set; }
    public bool Removed { get; set; }
    public bool? ParentRemoved { get; set; }
    public bool HeldForApproval { get; set; }

    public bool IsVisible => !Removed && ParentRemoved != true && !HeldForApproval;
}
