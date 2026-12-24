namespace RedditPodcastPoster.EpisodeLookup.Existence;

/// <summary>
/// One platform's direct fetch by episode id. An adapter makes that one fetch and reports it: no show walk, no title
/// search, no write.
/// </summary>
public interface ICatalogueExistenceSource
{
    string Platform { get; }

    Task<CatalogueExistenceResult> Exists(string episodeId, CancellationToken cancellationToken);
}
