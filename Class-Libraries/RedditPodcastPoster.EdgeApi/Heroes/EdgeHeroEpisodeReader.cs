using RedditPodcastPoster.EdgeApi.Clients;
using RedditPodcastPoster.PodcastServices.Abstractions.Heroes;

namespace RedditPodcastPoster.EdgeApi.Heroes;

public sealed class EdgeHeroEpisodeReader(IApiClient apiClient) : IHeroEpisodeReader
{
    public Task<IReadOnlyList<Guid>> GetHeroEpisodeIds(CancellationToken cancellationToken = default) =>
        apiClient.GetHeroEpisodeIds(cancellationToken);
}
