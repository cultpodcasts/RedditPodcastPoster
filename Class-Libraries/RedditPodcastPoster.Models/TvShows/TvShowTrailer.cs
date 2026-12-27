using System.Text.Json.Serialization;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.Models.Services;

namespace RedditPodcastPoster.Models.TvShows;

/// <summary>
/// A short video that promotes a <see cref="TvShow"/> (a trailer, teaser or clip). Same JSON shape as
/// <see cref="Films.FilmTrailer"/> (RPP #1412). It lives on the show document only: it has no TV episode, no search
/// document and no catalogue page of its own, and the show page lists it.
/// <see cref="Id"/> is the id of the podcast episode the trailer came from ("Attach as trailer"), so a re-sent attach
/// is recognised and the episode's old short link can be pointed at the show.
/// </summary>
public sealed class TvShowTrailer
{
    [JsonPropertyName("id")]
    [JsonPropertyOrder(1)]
    public Guid Id { get; set; }

    [JsonPropertyName("title")]
    [JsonPropertyOrder(2)]
    public string Title { get; set; } = string.Empty;

    /// <summary>The page that plays the trailer (YouTube when the source episode had it).</summary>
    [JsonPropertyName("url")]
    [JsonPropertyOrder(3)]
    public required Uri Url { get; set; }

    [JsonPropertyName("image")]
    [JsonPropertyOrder(4)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Uri? Image { get; set; }

    /// <summary>When the trailer was published (UTC), from the source episode.</summary>
    [JsonPropertyName("release")]
    [JsonPropertyOrder(5)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DateTime? Release { get; set; }

    [JsonPropertyName("duration")]
    [JsonPropertyOrder(6)]
    public TimeSpan Length { get; set; }

    /// <summary>
    /// Source episode Spotify / Apple / YouTube ids. Optional and omitted when empty. Used so a Spotify- or
    /// Apple-only re-find still matches this trailer.
    /// </summary>
    [JsonPropertyName("ids")]
    [JsonPropertyOrder(7)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public EpisodeIds? Ids { get; set; }

    /// <summary>
    /// Source episode YouTube / Spotify / Apple service URLs (url only). Optional and omitted when empty.
    /// <see cref="Url"/> remains the playback page; these let paste and indexer match every platform the episode had.
    /// </summary>
    [JsonPropertyName("services")]
    [JsonPropertyOrder(8)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, ServiceLink>? Services { get; set; }

    /// <summary>
    /// The social-post state (posted / tweeted / Bluesky) the source episode had when it was attached as this trailer
    /// (#1898), so the state and the post ids go with the item. Omitted when the episode had none. Not read by the
    /// posting jobs: a trailer is never a post candidate.
    /// </summary>
    [JsonPropertyName("postState")]
    [JsonPropertyOrder(9)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SocialPostState? PostState { get; set; }
}
