namespace RedditPodcastPoster.Models.News;

/// <summary>
/// A catalogue parent owned by exactly one <see cref="NewsOrganisation"/> (ADR 0008): a <see cref="NewsShow"/> or a
/// <see cref="NewsPodcast"/>. A <see cref="NewsReport"/> also carries the owner's id, but it is a playable, not a
/// parent.
/// </summary>
public interface INewsOrganisationChild
{
    /// <summary>The owning outlet. Required.</summary>
    Guid NewsOrganisationId { get; set; }

    /// <summary>Denormalised owning outlet name, for display without a join.</summary>
    string? NewsOrganisationName { get; set; }
}
