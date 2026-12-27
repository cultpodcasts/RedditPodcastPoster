namespace RedditPodcastPoster.Persistence.Abstractions.Repositories;

/// <summary>What a mutation of the elimination-terms list wants done (#1975).</summary>
public sealed record EliminationTermsChange(IReadOnlyList<string>? Terms, string? Rejection = null)
{
    /// <summary>The stored list already is what the caller wants; nothing is written.</summary>
    public static EliminationTermsChange Unchanged { get; } = new((IReadOnlyList<string>?)null);

    public static EliminationTermsChange Replace(IReadOnlyList<string> terms) => new(terms);

    public static EliminationTermsChange Reject(string reason) => new((IReadOnlyList<string>?)null, reason);
}

public enum EliminationTermsChangeStatus
{
    Committed,
    Unchanged,
    Rejected,

    /// <summary>Other writers kept winning the optimistic-concurrency race; the caller may retry.</summary>
    Conflict
}

public sealed record EliminationTermsChangeResult(EliminationTermsChangeStatus Status, string? Rejection = null);
