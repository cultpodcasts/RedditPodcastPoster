namespace RedditPodcastPoster.ContentPublisher.Models;

/// <summary>R2 key <c>tvshow-links</c>: <c>{ "shows": [ { "name", "urls": { "netflix": url } } ] }</c>.</summary>
public record TvShowLinks(TvShowLinksEntry[] Shows);

/// <summary>One show's watch links by service key, matched by the public show page on the show name.</summary>
public record TvShowLinksEntry(string Name, SortedDictionary<string, string> Urls);
