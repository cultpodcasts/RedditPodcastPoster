using Api.Models;

namespace Api.Services.EliminationTerms;

/// <summary>How many stored items a retroactive sweep marked removed.</summary>
public sealed record EliminationTermSweepCounts(int Episodes, int TvShowEpisodes, int NewsReports);

public interface IEliminationTermSweep
{
    /// <summary>
    /// Marks removed every stored podcast episode, TV episode and news report whose title or description contains
    /// <paramref name="term"/>. Null when the term is no longer listed, so nothing was done.
    /// </summary>
    Task<EliminationTermSweepCounts?> Sweep(string term, CancellationToken cancellationToken);
}

public interface IEliminationTermSweepQueue
{
    Task EnqueueAsync(EliminationTermSweepQueueMessage message, CancellationToken cancellationToken);
}
