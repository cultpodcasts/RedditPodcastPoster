using System.Text.Json.Serialization;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Models.Cosmos;
using RedditPodcastPoster.Models.Podcasts;

namespace RedditPodcastPoster.Models.News;

/// <summary>
/// First-class brand/programme under a <see cref="NewsOrganisation"/> (#1616): current-affairs series
/// (Panorama, A Current Affair) that stay in the news facet as <see cref="NewsReport"/> playables, rather
/// than <see cref="TvShows.TvShow"/> parents (which would put them in the TV facet). Desk reports may omit
/// the show (<see cref="NewsReport.NewsShowId"/> = null).
/// </summary>
[CosmosSelector(ModelType.NewsShow)]
public sealed class NewsShow : Publisher, IHasYouTubeIndexingSettings
{
    private List<AdditionalYouTubeChannel>? _additionalYouTubeChannels;

    public NewsShow()
    {
        Id = Guid.NewGuid();
        ModelType = ModelType.NewsShow;
    }

    /// <summary>
    /// Sets <see cref="Name"/> and a provisional, never-empty file key built from this constructor's own new
    /// <c>Id</c>. Setting <c>Id</c> in an object initializer afterwards does not update the key, and the key is not
    /// checked for uniqueness: code that saves a new item must set <c>FileKey</c> from <c>IFileKeyAllocator</c>.
    /// </summary>
    public NewsShow(string name) : this()
    {
        Name = name;
        FileKey = FileKeyFactory.GetNewsShowFileKey(name, Id);
    }

    /// <summary>
    /// The owning outlet. Required: a show always belongs to exactly one <see cref="NewsOrganisation"/>,
    /// and a <see cref="NewsReport"/> under the show carries the same id (validated at move/submit time).
    /// </summary>
    [JsonPropertyName("newsOrganisationId")]
    [JsonPropertyOrder(3)]
    public Guid NewsOrganisationId { get; set; }

    /// <summary>Denormalised owning outlet name, for display without a join.</summary>
    [JsonPropertyName("newsOrganisationName")]
    [JsonPropertyOrder(90)]
    public string? NewsOrganisationName { get; set; }

    /// <summary>
    /// Episode-discovery settings kept from the migrated podcast (JSON <c>indexing</c>). When
    /// <see cref="CatalogueIndexingSource.IsAutoIndexed"/>, the hourly indexer finds new playables.
    /// Omitted when unset.
    /// </summary>
    [JsonPropertyName("indexing")]
    [JsonPropertyOrder(300)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public CatalogueIndexingSource? Indexing { get; set; }

    /// <summary>
    /// The show's further YouTube channels beside its main <see cref="CatalogueIndexingSource.YouTubeChannelId"/>
    /// (same shape as <see cref="NewsOrganisation.AdditionalYouTubeChannels"/>, #1370). A show channel (for example
    /// the Nine A Current Affair channel) is owned by the show, not by the desk organisation.
    /// </summary>
    [JsonPropertyName("additionalYouTubeChannels")]
    [JsonPropertyOrder(301)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<AdditionalYouTubeChannel>? AdditionalYouTubeChannels
    {
        get => _additionalYouTubeChannels;
        set => _additionalYouTubeChannels = AdditionalYouTubeChannel.Normalise(value);
    }

    /// <summary>The YouTube discovery settings and hints live on <see cref="Indexing"/>.</summary>
    [JsonIgnore]
    public IYouTubeIndexingSettings? YouTubeIndexing => Indexing;

    /// <summary>The ids of <see cref="AdditionalYouTubeChannels"/>, in order (empty when none).</summary>
    public IReadOnlyList<string> AdditionalYouTubeChannelIdList() =>
        AdditionalYouTubeChannels?.Select(x => x.YouTubeChannelId).ToList() ?? [];

    /// <summary>The additional-channel entry for <paramref name="channelId"/>, or null when it is not one.</summary>
    public AdditionalYouTubeChannel? AdditionalYouTubeChannelFor(string? channelId) =>
        string.IsNullOrWhiteSpace(channelId)
            ? null
            : AdditionalYouTubeChannels?.FirstOrDefault(x =>
                string.Equals(x.YouTubeChannelId, channelId.Trim(), StringComparison.Ordinal));

    /// <summary>True when this show holds <paramref name="channelId"/> as one of its additional channels.</summary>
    public bool HoldsAdditionalYouTubeChannel(string? channelId) => AdditionalYouTubeChannelFor(channelId) != null;
}
