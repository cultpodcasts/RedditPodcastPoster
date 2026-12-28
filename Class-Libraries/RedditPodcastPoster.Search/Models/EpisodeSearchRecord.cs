using System.Text.Json.Serialization;
using Azure.Search.Documents.Indexes;
using Azure.Search.Documents.Indexes.Models;

namespace RedditPodcastPoster.Search.Models;

public class EpisodeSearchRecord
{
    [SimpleField(IsKey = true, IsFilterable = true, IsSortable = false, IsFacetable = false)]
    public required string Id { get; set; }

    /// <summary>
    /// Playable kind: Episode, TvShowEpisode, Film, or NewsReport.
    /// Omitted filter means all kinds.
    /// Null is omitted from the hourly upload until the live index has the field.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [SimpleField(IsFilterable = true, IsFacetable = true, IsSortable = false)]
    public string? ContentKind { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [SearchableField(AnalyzerName = LexicalAnalyzerName.Values.EnLucene, IsFilterable = false, IsFacetable = false,
        IsSortable = false)]
    public string? Title { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [SearchableField(IsFilterable = true, IsFacetable = true, AnalyzerName = LexicalAnalyzerName.Values.EnLucene,
        IsSortable = false)]
    public string? SeriesName { get; set; }

    /// <summary>
    /// Branded news show under <see cref="SeriesName"/> (RPP #1616, slice #1647). Null for every non-news kind and
    /// for desk reports, so only show reports carry it. Filterable so the show hub can query
    /// <c>newsShowId eq '&lt;show id&gt;'</c>; facetable for show filter chips. Null is omitted from the upload, so
    /// the field is added (like <see cref="Trailers"/>) with <c>CreateSearchIndex --update-existing --all-playables</c>
    /// first. Because a merge push cannot clear a field it omits, a report that leaves its show is cleared by the
    /// pull indexer, which projects an explicit null for both show fields (<c>PlayableSearchSources</c>).
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [SimpleField(IsFilterable = true, IsFacetable = true, IsSortable = false)]
    public string? NewsShowId { get; set; }

    /// <summary>
    /// Denormalised show name for the show hub and search display. Searchable and retrievable, not filterable.
    /// Null is omitted, like <see cref="NewsShowId"/>.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [SearchableField(AnalyzerName = LexicalAnalyzerName.Values.EnLucene, IsFilterable = false, IsFacetable = false,
        IsSortable = false)]
    public string? NewsShowName { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [SearchableField(AnalyzerName = LexicalAnalyzerName.Values.EnLucene, IsFilterable = false, IsSortable = false,
        IsFacetable = false)]
    public string? Description { get; set; }

    /// <summary>
    /// Legacy names for the index that is live today. A rebuilt index does not include them:
    /// <c>title</c>, <c>seriesName</c>, and <c>description</c> replace them. Null is omitted
    /// from the upload so the new index is not sent both shapes.
    /// </summary>
    [FieldBuilderIgnore]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? EpisodeTitle { get; set; }

    [FieldBuilderIgnore]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? PodcastName { get; set; }

    [FieldBuilderIgnore]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? EpisodeDescription { get; set; }

    [SimpleField(IsSortable = true, IsFacetable = false, IsFilterable = false)]
    public required DateTimeOffset Release { get; set; }

    /// <summary>
    /// News report only: <see cref="Release"/> is only a year (it sorts as 1 January), so a reader shows the year
    /// (#2024). The push omits it unless true, so other documents do not need the field. The news pull query always
    /// projects true or false, which clears it after a full date is set. The live index must have the field
    /// (<c>CreateSearchIndex --update-existing</c>) before a year-only report is pushed.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [SimpleField(IsSortable = false, IsFacetable = false, IsFilterable = false)]
    public bool? ReleaseYearOnly { get; set; }

    [SimpleField(IsSortable = false, IsFacetable = false, IsFilterable = false)]
    public required string Duration { get; set; }

    [SimpleField(IsSortable = false, IsFilterable = false, IsFacetable = false)]
    public string? SpotifyId { get; set; }

    [SimpleField(IsSortable = false, IsFilterable = false, IsFacetable = false)]
    public string? AppleId { get; set; }

    [SimpleField(IsSortable = false, IsFilterable = false, IsFacetable = false)]
    public string? PodcastAppleId { get; set; }

    [SimpleField(IsSortable = false, IsFilterable = false, IsFacetable = false)]
    public string? YoutubeId { get; set; }

    [SimpleField(IsSortable = false, IsFilterable = false, IsFacetable = false)]
    public required string BBC { get; set; }

    [SimpleField(IsSortable = false, IsFilterable = false, IsFacetable = false)]
    public required string InternetArchive { get; set; }

    /// <summary>
    /// Compact service URLs that are not reconstructed from Spotify/Apple/YouTube ids
    /// (<c>key:payload|...</c>). Empty string when none — never null (Azure Search merge ignores null).
    /// </summary>
    [SimpleField(IsSortable = false, IsFilterable = false, IsFacetable = false)]
    public string Svc { get; set; } = string.Empty;

    [SearchableField(IsFilterable = true, IsFacetable = true, AnalyzerName = LexicalAnalyzerName.Values.EnLucene)]
    public required string[] Subjects { get; set; }

    [SearchableField(AnalyzerName = LexicalAnalyzerName.Values.EnLucene, IsFilterable = false, IsFacetable = false,
        IsSortable = false, IsHidden = true)]
    public required string PublisherSearchTerms { get; set; }

    [SearchableField(AnalyzerName = LexicalAnalyzerName.Values.EnLucene, IsFilterable = false, IsFacetable = false,
        IsSortable = false, IsHidden = true)]
    public required string EpisodeSearchTerms { get; set; }

    [SimpleField(IsSortable = false, IsFacetable = false, IsFilterable = false)]
    public string? Image { get; set; }

    /// <summary>
    /// Film only: its trailers as <c>{duration}|{url}|{title}</c> (<see cref="Formatting.FilmTrailerSearchToken"/>).
    /// Trailers get no documents of their own. Retrievable, not searchable, so it costs no index terms.
    /// Null is omitted from the upload, so other kinds (and films with no trailers) never send it; an empty array
    /// clears it (Azure Search merge ignores null). Added to a live index with <c>CreateSearchIndex --update-existing</c>.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [SimpleField(IsSortable = false, IsFacetable = false, IsFilterable = false)]
    public string[]? Trailers { get; set; }

    /// <summary>
    /// Extra YouTube uploads of this item as <c>{youTubeId}|{release}|{channelName}</c>
    /// (<see cref="Formatting.YouTubeAlternateSearchToken"/>; RPP #1411). Retrievable, not searchable, so it costs
    /// no index terms. Null is omitted from the upload. The live index must have the field
    /// (<c>CreateSearchIndex --update-existing</c>) before any document carries it, because Azure Search rejects a
    /// document with an unknown field. Added to a live index the same way as <see cref="Trailers"/>.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [SimpleField(IsSortable = false, IsFacetable = false, IsFilterable = false)]
    public string[]? YouTubeAlternates { get; set; }

    /// <summary>
    /// Film only: other titles the film is known by (original, alternative and translated titles; RPP #1431).
    /// Searchable, so a search for "Father's House" finds Faderhuset, and retrievable for the film page.
    /// Null is omitted from the upload, so other kinds (and films with none) never send it. The live index must have
    /// the field (<c>CreateSearchIndex --update-existing</c>) before any document carries it, because Azure Search
    /// rejects a document with an unknown field.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [SearchableField(AnalyzerName = LexicalAnalyzerName.Values.StandardLucene, IsFilterable = false, IsFacetable = false,
        IsSortable = false)]
    public string[]? AlternativeTitles { get; set; }

    /// <summary>
    /// Film or TV-episode IMDb title id (<c>tt…</c>). Retrievable for public identity-service links (RPP #1437), not
    /// searchable. Null is omitted from the upload. The live index must have the field
    /// (<c>CreateSearchIndex --update-existing</c>) before any document carries it.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [SimpleField(IsSortable = false, IsFacetable = false, IsFilterable = false)]
    public string? ImdbId { get; set; }

    /// <summary>
    /// Film TMDB movie id, or a TV episode's own TMDB episode id. Retrievable for public identity-service links
    /// (RPP #1437). Null is omitted from the upload. The live index must have the field first.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [SimpleField(IsSortable = false, IsFacetable = false, IsFilterable = false)]
    public int? TmdbId { get; set; }

    /// <summary>TV episode TheTVDB episode id. Retrievable for public identity-service links (RPP #1437).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [SimpleField(IsSortable = false, IsFacetable = false, IsFilterable = false)]
    public long? TvdbId { get; set; }

    /// <summary>Parent TV show IMDb title id, denormalised onto episode documents (RPP #1437).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [SimpleField(IsSortable = false, IsFacetable = false, IsFilterable = false)]
    public string? SeriesImdbId { get; set; }

    /// <summary>Parent TV show TMDB series id, denormalised onto episode documents (RPP #1437).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [SimpleField(IsSortable = false, IsFacetable = false, IsFilterable = false)]
    public int? SeriesTmdbId { get; set; }

    /// <summary>Parent TV show TheTVDB series id, denormalised onto episode documents (RPP #1437).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [SimpleField(IsSortable = false, IsFacetable = false, IsFilterable = false)]
    public long? SeriesTvdbId { get; set; }

    // Retrievable so flix/search cards and episode pages can show language flags.
    // Still filterable+facetable for subject language chips (English ≈ null).
    [SimpleField(IsFilterable = true, IsFacetable = true)]
    public string? Lang { get; set; }
}