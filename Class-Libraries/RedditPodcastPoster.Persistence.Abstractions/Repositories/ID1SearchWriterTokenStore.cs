using RedditPodcastPoster.Models.Search;

namespace RedditPodcastPoster.Persistence.Abstractions.Repositories;

/// <summary>Reads and saves the <see cref="D1SearchWriterToken"/> LookUps singleton (#1918).</summary>
public interface ID1SearchWriterTokenStore
{
    Task<D1SearchWriterToken?> GetAsync(CancellationToken cancellationToken = default);

    Task SaveAsync(D1SearchWriterToken token, CancellationToken cancellationToken = default);
}
