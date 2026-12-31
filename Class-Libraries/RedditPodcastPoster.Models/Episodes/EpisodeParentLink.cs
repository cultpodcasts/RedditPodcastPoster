namespace RedditPodcastPoster.Models.Episodes;

/// <summary>
/// The one rule for an episode's news organisation members (ADR 0008): <see cref="Episode.NewsOrganisationId"/> and
/// <see cref="Episode.NewsOrganisationName"/> are both null, or both set (a non-empty id and a non-blank name).
/// </summary>
public static class EpisodeParentLink
{
    /// <exception cref="InvalidOperationException">Only one member is set, or a set member is empty.</exception>
    public static void Validate(Episode episode)
    {
        ArgumentNullException.ThrowIfNull(episode);
        var absent = episode.NewsOrganisationId is null && episode.NewsOrganisationName is null;
        var present = episode.NewsOrganisationId is { } id && id != Guid.Empty &&
                      !string.IsNullOrWhiteSpace(episode.NewsOrganisationName);
        if (!absent && !present)
        {
            throw new InvalidOperationException(
                $"Episode '{episode.Id}' must have both NewsOrganisationId and NewsOrganisationName, or neither.");
        }
    }
}