using System.Text.Json.Serialization;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Models.Cosmos;
using RedditPodcastPoster.Models.Podcasts;

namespace RedditPodcastPoster.Models.TvShows;

[CosmosSelector(ModelType.TvShow)]
public sealed class TvShow : Publisher, ITvCanonical, IHasYouTubeIndexingSettings
{
    public TvShow()
    {
        Id = Guid.NewGuid();
        ModelType = ModelType.TvShow;
    }

    /// <summary>
    /// Sets <see cref="Name"/> and a provisional, never-empty file key built from this constructor's own new
    /// <c>Id</c>. Setting <c>Id</c> in an object initializer afterwards does not update the key, and the key is not
    /// checked for uniqueness: code that saves a new item must set <c>FileKey</c> from <c>IFileKeyAllocator</c>.
    /// </summary>
    public TvShow(string name) : this()
    {
        Name = name;
        FileKey = FileKeyFactory.GetTvShowFileKey(name, Id);
    }

    /// <summary>IMDb title id (<c>tt…</c>) for this programme. Omitted when unknown.</summary>
    [JsonPropertyName("imdbId")]
    [JsonPropertyOrder(143)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ImdbId { get; set; }

    /// <summary>TheTVDB series id. Omitted when unknown.</summary>
    [JsonPropertyName("tvdbId")]
    [JsonPropertyOrder(144)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? TvdbId { get; set; }

    /// <summary>TMDB series id. Omitted when unknown.</summary>
    [JsonPropertyName("tmdbId")]
    [JsonPropertyOrder(142)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? TmdbId { get; set; }

    /// <summary>
    /// Trailers, teasers and clips of this show, in display order (RPP #1412). Omitted when there are none. Same
    /// shape as <c>Film.trailers</c>. A trailer is not a TV episode: it has no search document and no episode page.
    /// </summary>
    [JsonPropertyName("trailers")]
    [JsonPropertyOrder(153)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<TvShowTrailer>? Trailers { get; set; }

    /// <summary>
    /// The news organisation this programme belongs to (the "belongs to news org" facet, #1414 / #1658, for example
    /// Dateline under NBC News). The show keeps its own kind: it stays a <see cref="TvShow"/>, not a
    /// <see cref="News.NewsShow"/>, and a hub for the organisation lists it by this facet. Optional: a show without
    /// one is unchanged, and the property is omitted from the document when null.
    /// </summary>
    [JsonPropertyName("newsOrganisationId")]
    [JsonPropertyOrder(160)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? NewsOrganisationId { get; set; }

    /// <summary>
    /// Episode-discovery settings kept from the migrated podcast (JSON <c>indexing</c>). When
    /// <see cref="CatalogueIndexingSource.IsAutoIndexed"/>, the hourly indexer finds new playables.
    /// Omitted when unset.
    /// </summary>
    [JsonPropertyName("indexing")]
    [JsonPropertyOrder(300)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public CatalogueIndexingSource? Indexing { get; set; }

    /// <summary>True when a trailer came from the episode with this id.</summary>
    public bool HasTrailer(Guid episodeId) => Trailers?.Any(trailer => trailer.Id == episodeId) == true;

    /// <summary>
    /// Appends the trailers of <paramref name="source"/> that this show does not hold yet (by <see cref="TvShowTrailer.Id"/>),
    /// keeping this show's own order first and then the source's order. Used when a show is merged into this one so
    /// deleting the source does not lose its trailers (RPP #1412). Returns the trailers that were added.
    /// </summary>
    public IReadOnlyList<TvShowTrailer> AdoptTrailersFrom(TvShow source)
    {
        ArgumentNullException.ThrowIfNull(source);
        var adopted = new List<TvShowTrailer>();
        foreach (var trailer in source.Trailers ?? [])
        {
            if (HasTrailer(trailer.Id))
            {
                continue;
            }

            (Trailers ??= []).Add(trailer);
            adopted.Add(trailer);
        }

        return adopted;
    }

    /// <summary>The YouTube discovery settings and hints live on <see cref="Indexing"/>.</summary>
    [JsonIgnore]
    public IYouTubeIndexingSettings? YouTubeIndexing => Indexing;
}
