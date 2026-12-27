using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;

namespace RedditPodcastPoster.Episodes.TestSupport.Fakes;

/// <summary>In-memory <see cref="IEpisodeLookupMissesStore"/> for Index miss-memory persistence rules (#1558).</summary>
public sealed class InMemoryEpisodeLookupMissesStore : IEpisodeLookupMissesStore
{
    private readonly Dictionary<Guid, EpisodeLookupMisses> _docs = new();

    public IReadOnlyList<EpisodeLookupMisses> Upserted { get; } = new List<EpisodeLookupMisses>();

    public IReadOnlyList<Guid> Deleted { get; } = new List<Guid>();

    private List<EpisodeLookupMisses> UpsertedList => (List<EpisodeLookupMisses>)Upserted;

    private List<Guid> DeletedList => (List<Guid>)Deleted;

    public void Seed(EpisodeLookupMisses document)
    {
        ArgumentNullException.ThrowIfNull(document);
        _docs[document.Id] = Clone(document);
    }

    public Task<EpisodeLookupMisses?> GetAsync(Guid podcastId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(_docs.TryGetValue(podcastId, out var doc) ? Clone(doc) : null);
    }

    public Task UpsertAsync(EpisodeLookupMisses document, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(document);
        cancellationToken.ThrowIfCancellationRequested();
        var copy = Clone(document);
        _docs[document.Id] = copy;
        UpsertedList.Add(Clone(document));
        return Task.CompletedTask;
    }

    public Task DeleteAsync(Guid podcastId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _docs.Remove(podcastId);
        DeletedList.Add(podcastId);
        return Task.CompletedTask;
    }

    private static EpisodeLookupMisses Clone(EpisodeLookupMisses document) => new()
    {
        Id = document.Id,
        Misses = document.Misses.Select(m => new EpisodeLookupMiss
        {
            EpisodeId = m.EpisodeId,
            Platform = m.Platform,
            NewestCatalogueId = m.NewestCatalogueId,
            ShowTotal = m.ShowTotal,
            LastFullAttemptUtc = m.LastFullAttemptUtc
        }).ToList()
    };
}
