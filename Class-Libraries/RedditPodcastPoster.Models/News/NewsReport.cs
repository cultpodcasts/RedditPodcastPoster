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

    /// <summary>
    /// Denormalise parent <see cref="NewsShow"/> fields onto this playable (#1616, cascade #1644). A report has
    /// one set of parent-projection fields (<c>parentRemoved</c>, <c>publisherSearchTerms</c>,
    /// <c>publisherLanguage</c>), so the show — the nearest ancestor — stands in for the organisation for those
    /// fields (mirrors <see cref="SetNewsOrganisationProperties"/>); either ancestor's removal hides the report,
    /// so pass <paramref name="organisationRemoved"/> when the owning <see cref="NewsOrganisation"/>'s state is known.
    /// A null show clears the show pair only (move to desk); the organisation fields stay as they are.
    /// First flag = projection fields; second = parent <c>_ts</c> / metadata version only.
    /// </summary>
    public (bool Updated, bool UpdatedMetadata) SetNewsShowProperties(NewsShow? show, bool? organisationRemoved = null)
    {
        var updated = false;
        var showId = show?.Id;
        if (NewsShowId != showId)
        {
            NewsShowId = showId;
            updated = true;
        }

        var name = show?.Name.Trim();
        if (NewsShowName != name)
        {
            NewsShowName = name;
            updated = true;
        }

        if (show is not null)
        {
            var effectiveRemoved = EffectiveParentRemoved(organisationRemoved, show.Removed);
            if (ParentRemoved != effectiveRemoved)
            {
                ParentRemoved = effectiveRemoved;
                updated = true;
            }

            var searchTerms = show.SearchTerms?.Trim();
            if (PublisherSearchTerms != searchTerms)
            {
                PublisherSearchTerms = searchTerms;
                updated = true;
            }

            var language = show.Language?.Trim();
            if (PublisherLanguage != language)
            {
                PublisherLanguage = language;
                updated = true;
            }
        }

        var updatedMetadata = false;
        if (show is not null && ParentMetadataVersion != show.Timestamp)
        {
            ParentMetadataVersion = show.Timestamp;
            updatedMetadata = true;
        }

        return (updated, updatedMetadata);
    }

    /// <summary>
    /// Cascade update from an owning <see cref="NewsOrganisation"/> (#1644). Desk reports (<paramref name="show"/>
    /// is null and <see cref="NewsShowId"/> is null) take the organisation's full projection; show reports keep
    /// the show's <c>PublisherSearchTerms</c>, <c>PublisherLanguage</c>, and <c>ParentMetadataVersion</c> while
    /// combining <c>organisation.Removed</c> and <c>show.Removed</c> into <c>ParentRemoved</c>.
    /// </summary>
    public (bool Updated, bool UpdatedMetadata) SyncOrganisationCascade(
        NewsOrganisation organisation,
        NewsShow? show)
    {
        if (show is not null)
        {
            var updated = false;
            if (NewsOrganisationId != organisation.Id)
            {
                NewsOrganisationId = organisation.Id;
                updated = true;
            }

            var orgName = organisation.Name.Trim();
            if (NewsOrganisationName != orgName)
            {
                NewsOrganisationName = orgName;
                updated = true;
            }

            var (showUpdated, updatedMetadata) = SetNewsShowProperties(show, organisation.Removed);
            return (updated || showUpdated, updatedMetadata);
        }

        if (NewsShowId is not null)
        {
            // Orphaned show report whose show document was missing: refresh org identity and force ParentRemoved=true
            // if the organisation is removed, without overwriting show-owned search terms, language, or un-removing.
            var updated = false;
            if (NewsOrganisationId != organisation.Id)
            {
                NewsOrganisationId = organisation.Id;
                updated = true;
            }

            var orgName = organisation.Name.Trim();
            if (NewsOrganisationName != orgName)
            {
                NewsOrganisationName = orgName;
                updated = true;
            }

            if (organisation.Removed == true && ParentRemoved != true)
            {
                ParentRemoved = true;
                updated = true;
            }

            return (updated, false);
        }

        return SetNewsOrganisationProperties(organisation);
    }

    private static bool? EffectiveParentRemoved(bool? organisationRemoved, bool? showRemoved) =>
        (organisationRemoved == true || showRemoved == true)
            ? true
            : showRemoved ?? organisationRemoved;
}
