using RedditPodcastPoster.DependencyInjection;
using RedditPodcastPoster.Text.EliminationTerms;

namespace RedditPodcastPoster.Persistence.Lookups;

/// <summary>
/// The elimination terms, re-read once they are <see cref="Lifetime"/> old, so a term added or removed through the
/// admin routes reaches a warm host without a restart. A failed read is not cached.
/// </summary>
public class ExpiringEliminationTermsProvider(
    IEliminationTermsProviderFactory factory,
    TimeProvider timeProvider) : IAsyncInstance<IEliminationTermsProvider>
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(5);

    private readonly object _gate = new();
    private Task<IEliminationTermsProvider>? _instance;
    private long _read;

    public Task<IEliminationTermsProvider> GetAsync(CancellationToken cancellationToken = default)
    {
        Task<IEliminationTermsProvider> task;
        lock (_gate)
        {
            var current = _instance;
            if (current is null || current.IsFaulted || current.IsCanceled ||
                (current.IsCompletedSuccessfully && timeProvider.GetElapsedTime(_read) >= Lifetime))
            {
                _read = timeProvider.GetTimestamp();
                current = _instance = factory.Create(cancellationToken);
            }

            task = current;
        }

        return task.WaitAsync(cancellationToken);
    }
}
