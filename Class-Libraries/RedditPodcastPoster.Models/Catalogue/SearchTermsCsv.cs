namespace RedditPodcastPoster.Models.Catalogue;

/// <summary>Search terms are one comma-separated string. Every save of them goes through <see cref="Trim"/>.</summary>
public static class SearchTermsCsv
{
    /// <summary>
    /// Trims each item and drops empty ones; "" when no item is left. Items are joined with ", ": search reads a bare
    /// comma between two digits as part of one word.
    /// </summary>
    public static string Trim(string searchTerms) =>
        string.Join(", ", searchTerms.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries));
}
