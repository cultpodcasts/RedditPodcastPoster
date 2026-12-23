namespace Api.Models;

/// <summary>A subject suggestion as submitted on the supervised DiscoveryCuration POST (before validation).</summary>
public sealed record DiscoverySubjectSuggestionInput(
    Guid ResultId,
    string? Subject,
    string? Reason,
    IReadOnlyList<string?>? MatchedTerms);
