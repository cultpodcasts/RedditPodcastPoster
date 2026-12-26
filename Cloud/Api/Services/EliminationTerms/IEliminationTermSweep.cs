using System.Text.Json.Serialization;
using Api.Models;

namespace Api.Services.EliminationTerms;

/// <summary>How many stored items a retroactive sweep marked removed.</summary>
public sealed record EliminationTermSweepCounts(int Episodes, int TvShowEpisodes, int NewsReports);

/// <summary>One stored item matching a term; only what counting needs.</summary>
public sealed class EliminationTermMatch
{
    [JsonPropertyName("removed")]
    public bool Removed { get; set; }
}

public interface IEliminationTermSweep
{
    /// <summary>
    /// How many stored items <see cref="Sweep"/> would mark removed for <paramref name="term"/>, listed or not.
    /// Changes nothing.
    /// </summary>
    Task<EliminationTermSweepCounts> Count(string term, CancellationToken cancellationToken);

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
