using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.Models.Services;

namespace RedditPodcastPoster.PodcastServices.YouTube.Resolvers;

/// <summary>
/// Id-only projection of an episode (a parameterless type with settable members, as the Cosmos member-init
/// projection requires) used to learn which YouTube videos a podcast's episodes already own (#1675).
/// </summary>
public class EpisodeYouTubeIdsRow
{
    public Guid Id { get; set; }
    public EpisodeIds? Ids { get; set; }

    /// <summary>Carried so a pre-backfill row with only <c>services.youtube.url</c> still yields its video id (#1824).</summary>
    public Dictionary<string, ServiceLink>? Services { get; set; }
}
