using System.Text.Json.Serialization;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Models.Cosmos;

namespace RedditPodcastPoster.Models.News;

/// <summary>
/// Playable news report under a <see cref="NewsOrganisation"/>.
/// Platform presence is <see cref="Playable.Services"/> (URLs/images).
/// Compact <see cref="YouTubeId"/> is synced from <c>services.youtube.url</c> for search;
/// no Spotify/Apple id members.
/// Release is a calendar date (no time-of-day).
/// </summary>
[CosmosSelector(ModelType.NewsReport)]
public sealed class NewsReport : Playable, ICatalogueYouTubeItem
{
    public NewsReport()
    {
        Id = Guid.NewGuid();
        ModelType = ModelType.NewsReport;
    }

    public NewsReport(string title) : this()
    {
        Title = title;
    }

    [JsonPropertyName("newsOrganisationId")]
    [JsonPropertyOrder(3)]
    public Guid NewsOrganisationId { get; set; }

    [JsonPropertyName("newsOrganisationName")]
    [JsonPropertyOrder(90)]
    public string? NewsOrganisationName { get; set; }

    /// <summary>
    /// Optional branded show under the owning <see cref="NewsOrganisation"/> (#1616: Panorama,
    /// A Current Affair). When set, it must belong to <see cref="NewsOrganisationId"/>; desk reports omit it.
    /// Slice 1 stores the field only — the cascade that denormalises it lands in the indexer/cascade slice.
    /// </summary>
    [JsonPropertyName("newsShowId")]
    [JsonPropertyOrder(4)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? NewsShowId { get; set; }

    /// <summary>Denormalised <see cref="NewsShow.Name"/> for display and search projection.</summary>
    [JsonPropertyName("newsShowName")]
    [JsonPropertyOrder(91)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? NewsShowName { get; set; }

    private string? _youTubeId;

    /// <summary>
    /// Compact YouTube video id. Synced from <c>services.youtube.url</c> on catalogue edits
    /// so Azure Search can project <c>youtubeId</c>. No Spotify/Apple id members.
    /// </summary>
    [JsonPropertyName("youTubeId")]
    [JsonPropertyOrder(152)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? YouTubeId
    {
        get => _youTubeId;
        set => _youTubeId = string.IsNullOrWhiteSpace(value) ? null : value;
    }

    /// <summary>
    /// Denormalise parent NewsOrganisation fields onto this playable (mirrors
    /// <c>Episode.SetPodcastProperties</c> / <c>TvShowEpisode.SetTvShowProperties</c>).
    /// First flag = projection fields; second = parent <c>_ts</c> / metadata version only.
    /// </summary>
    public (bool Updated, bool UpdatedMetadata) SetNewsOrganisationProperties(NewsOrganisation organisation)
    {
        var updated = false;
        if (NewsOrganisationId != organisation.Id)
        {
            NewsOrganisationId = organisation.Id;
            updated = true;
        }

        var name = organisation.Name.Trim();
        if (NewsOrganisationName != name)
        {
            NewsOrganisationName = name;
            updated = true;
        }

        if (ParentRemoved != organisation.Removed)
        {
            ParentRemoved = organisation.Removed;
            updated = true;
        }

        var searchTerms = organisation.SearchTerms?.Trim();
        if (PublisherSearchTerms != searchTerms)
        {
            PublisherSearchTerms = searchTerms;
            updated = true;
        }

        var language = organisation.Language?.Trim();
        if (PublisherLanguage != language)
        {
            PublisherLanguage = language;
            updated = true;
        }

        var updatedMetadata = false;
        if (ParentMetadataVersion != organisation.Timestamp)
        {
            ParentMetadataVersion = organisation.Timestamp;
            updatedMetadata = true;
        }

        return (updated, updatedMetadata);
    }
}
