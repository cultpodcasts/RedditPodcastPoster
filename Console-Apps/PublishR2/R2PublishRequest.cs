namespace PublishR2;

public class R2PublishRequest
{
    public required R2PublishTarget Target { get; init; }
}

public enum R2PublishTarget
{
    Languages,
    People,
    SearchSuggestions,
    Subjects,
    Homepage,
    TvShowLinks,
    /// <summary>
    /// Edge lookup JSON only: languages, people, search-suggestions, subjects, TV show watch links.
    /// Does not include homepage, homepage-ssr, feed, or discovery-info.
    /// </summary>
    Lookups,
    All
}
