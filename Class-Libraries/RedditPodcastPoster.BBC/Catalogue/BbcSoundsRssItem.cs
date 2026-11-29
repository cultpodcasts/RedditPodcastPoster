namespace RedditPodcastPoster.BBC.Catalogue;

public sealed record BbcSoundsRssItem(string Title, DateTime ReleaseUtc, string ProgrammePid, Uri PlayUrl);
