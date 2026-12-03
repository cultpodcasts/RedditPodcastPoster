using System.Text.Json.Serialization;
using RedditPodcastPoster.Models.Cosmos;

namespace CultPodcasts.DatabasePublisher.PublicModels;

/// <summary>
/// A branded news programme under a <see cref="PublicNewsOrganisation"/> (#1616). The organisation file
/// keeps every report under the organisation (its hub = shows + desk); this file holds only the reports
/// whose <c>newsShowId</c> is this show, so the show hub can render from one file.
/// </summary>
public sealed class PublicNewsShow(Guid id) : PublicCatalogueEntity(id, ModelType.NewsShow)
{
    [JsonPropertyName("name")]
    [JsonPropertyOrder(3)]
    public string? Name { get; set; }

    [JsonPropertyName("newsOrganisationId")]
    [JsonPropertyOrder(5)]
    public Guid? NewsOrganisationId { get; set; }

    [JsonPropertyName("newsOrganisationName")]
    [JsonPropertyOrder(6)]
    public string? NewsOrganisationName { get; set; }

    [JsonPropertyName("reports")]
    [JsonPropertyOrder(11)]
    public List<PublicNewsReport> Reports { get; set; } = new();
}
