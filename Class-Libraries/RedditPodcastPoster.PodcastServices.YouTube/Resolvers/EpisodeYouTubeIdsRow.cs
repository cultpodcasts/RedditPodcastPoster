using RedditPodcastPoster.Models.Podcasts;

namespace RedditPodcastPoster.PodcastServices.YouTube.Resolvers;

/// <summary>
/// Id-only projection of an episode (a parameterless type with settable members, as the Cosmos member-init
/// projection requires) used to learn which YouTube videos a podcast's episodes already own (#1675).
/// </summary>
public class EpisodeYouTubeIdsRow
{
    public Guid Id { get; set; }
    public EpisodeIds? Ids { get; set; }
}
