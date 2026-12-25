using System.Text.Json.Serialization;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.Models.Services;

namespace RedditPodcastPoster.Models.HomePage;

public class RecentEpisode
{
    [JsonIgnore] private static readonly TimeZoneInfo London = TimeZoneInfo.FindSystemTimeZoneById("GMT Standard Time");

    [JsonPropertyName("episodeId")]
    public required Guid EpisodeId { get; set; }

    [JsonPropertyName("id")]
    public Guid Id => EpisodeId;

    [JsonPropertyName("podcastName")]
    public required string PodcastName { get; set; }

    [JsonPropertyName("episodeTitle")]
    public required string EpisodeTitle { get; set; }

    [JsonPropertyName("episodeDescription")]
    public required string EpisodeDescription { get; set; }

    [JsonPropertyName("length")]
    public TimeSpan Length { get; set; }

    [JsonPropertyName("duration")]
    public TimeSpan Duration => Length;

    [JsonPropertyName("release")]
    public DateTime Release { get; set; }

    /// <summary>
    /// #2024: true when a news report's release is only a year, so the site shows the year alone. Omitted otherwise.
    /// </summary>
    [JsonPropertyName("releaseYearOnly")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? ReleaseYearOnly { get; set; }

    [JsonPropertyName("releaseDayDisplay")]
    public string ReleaseDayDisplay => TimeZoneInfo
        .ConvertTime(Release, TimeZoneInfo.Utc, London)
        .ToString("dddd d MMMM");

    [JsonPropertyName("ids")]
    public EpisodeIds? Ids { get; set; }

    [JsonPropertyName("services")]
    public Dictionary<string, ServiceLink>? Services { get; set; }

    [JsonPropertyName("subjects")]
    public string[]? Subjects { get; set; }

    [JsonPropertyName("image")]
    public Uri? Image { get; set; } = null;

    /// <summary>
    /// #1500: true when a curator removed this episode's image (<see cref="Image"/> is then null). The site shows no
    /// art rather than the YouTube thumbnail it otherwise synthesizes from the YouTube id. Omitted otherwise, so other
    /// rows are unchanged.
    /// </summary>
    [JsonPropertyName("imageRemoved")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? ImageRemoved { get; set; }

    /// <summary>
    /// IETF language tag when non-English. Null/absent means English (or unknown treated as English).
    /// </summary>
    [JsonPropertyName("language")]
    public string? Language { get; set; }

    /// <summary>
    /// Playable kind: <c>NewsReport</c>, <c>TvShowEpisode</c> or <c>Film</c> (same names as the API's
    /// <c>contentKind</c>). Omitted for a podcast episode, so podcast rows are byte-for-byte unchanged and an
    /// absent value means <c>Episode</c>. For the other kinds <see cref="PodcastName"/> carries the news
    /// organisation or TV show name (a film has no parent: its own name), and <see cref="EpisodeId"/> /
    /// <see cref="Id"/> is the playable's GUID, from which the website builds its short-id page link.
    /// </summary>
    [JsonPropertyName("contentKind")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ContentKind { get; set; }
}