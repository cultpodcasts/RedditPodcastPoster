using System.Text.Json.Serialization;
using RedditPodcastPoster.Models.Services;

namespace Api.Dtos;

/// <summary>
/// PATCH body for <c>film/{id}</c>. A film is a publisher that is also playable, so this is the IMDb canonical id,
/// the shared publisher fields (publisher, description, removed, search terms, hashtag and language live on the publisher) and the playable
/// fields a film has. There is no title (the display name is <c>name</c>, which is changed by <c>POST film/name/{identifier}</c>).
/// Omitted (null) = unchanged.
/// </summary>
public class FilmChangeRequest : PublisherFieldsChangeRequest
{
    /// <summary>IMDb title id <c>tt</c> + 7 to 10 digits. <c>""</c> clears; anything else is a 400.</summary>
    [JsonPropertyName("imdbId")]
    public string? ImdbId { get; set; }

    /// <summary>TMDB movie id. <c>0</c> clears; negative is a 400.</summary>
    [JsonPropertyName("tmdbId")]
    public int? TmdbId { get; set; }

    /// <summary>
    /// Per-key link patch, as the episode edit API: a blank <c>url</c> and <c>image</c> removes the key; otherwise the
    /// key is resolved from the URL (so a YouTube URL lands under <c>youtube</c>). A URL must be absolute http(s).
    /// </summary>
    [JsonPropertyName("services")]
    public Dictionary<string, ServiceLink>? Services { get; set; }

    /// <summary>
    /// The trailers to keep, in display order, each with an optional new title. Trailers left out are removed;
    /// [] removes all. An id the film does not have is a 400. Trailers are added by POST episode/.../trailer.
    /// Send <see cref="ExpectedTrailerIds"/> with this field. A stored trailer whose id is not in that list is a 409.
    /// </summary>
    [JsonPropertyName("trailers")]
    public FilmTrailerChangeRequest[]? Trailers { get; set; }

    /// <summary>
    /// Trailer ids the client last saw. When <see cref="Trailers"/> is sent, a stored trailer whose id is not in
    /// this list is a 409 and nothing is saved. Omitted or empty means the client listed no trailer ids.
    /// </summary>
    [JsonPropertyName("expectedTrailerIds")]
    public Guid[]? ExpectedTrailerIds { get; set; }

    /// <summary>
    /// Additional YouTube uploads to keep, in display order (RPP #1411). Existing entries are identified by
    /// <c>youTubeId</c>; a new entry is added from a YouTube <c>url</c>. Entries left out are removed; [] removes
    /// all. Send <see cref="ExpectedAdditionalYouTubeIds"/> with this field. A stored id not in that list is a 409.
    /// </summary>
    [JsonPropertyName("additionalYouTube")]
    public YouTubeAlternateChangeRequest[]? AdditionalYouTube { get; set; }

    /// <summary>
    /// Additional YouTube ids the client last saw. When <see cref="AdditionalYouTube"/> is sent, a stored id that is
    /// not in this list is a 409 and nothing is saved.
    /// </summary>
    [JsonPropertyName("expectedAdditionalYouTubeIds")]
    public string[]? ExpectedAdditionalYouTubeIds { get; set; }

    /// <summary>
    /// The YouTube id of an additional upload to swap into the primary <c>services.youtube</c> (RPP #1411). The
    /// previous primary becomes an additional upload. The id must be in <see cref="AdditionalYouTube"/> when that
    /// field is sent, otherwise it must already be on the film. Unknown id is a 400.
    /// </summary>
    [JsonPropertyName("promoteYouTubeId")]
    public string? PromoteYouTubeId { get; set; }

    /// <summary>
    /// The film's identity image (TMDB backdrop or poster; RPP #1435). <c>""</c> clears; otherwise an absolute http(s)
    /// URL. Omitted (null) = unchanged. A value sent here is not overwritten by identity fill in the same PATCH.
    /// </summary>
    [JsonPropertyName("image")]
    public string? Image { get; set; }

    /// <summary>
    /// Other titles the film is known by (RPP #1431). Replaces the list; [] clears it; blanks and the film's own name are
    /// dropped, duplicates are removed (case-insensitive), titles are trimmed. [] (a curator cleared them, or TMDB had
    /// none) is not filled again, unless a later PATCH changes the IMDb or TMDB id and does not send this field.
    /// </summary>
    [JsonPropertyName("alternativeTitles")]
    public string[]? AlternativeTitles { get; set; }

    /// <summary>A year <c>yyyy</c> or a calendar date <c>yyyy-MM-dd</c>. Anything else is a 400.</summary>
    [JsonPropertyName("release")]
    public string? Release { get; set; }

    /// <summary>TimeSpan, e.g. <c>1:42:00</c>. Invalid or negative is a 400.</summary>
    [JsonPropertyName("duration")]
    public string? Duration { get; set; }

    [JsonPropertyName("explicit")]
    public bool? Explicit { get; set; }

    [JsonPropertyName("ignored")]
    public bool? Ignored { get; set; }

    /// <summary>Replaces the curator subjects; [] clears. Dropped subjects are remembered as removed.</summary>
    [JsonPropertyName("subjects")]
    public string[]? Subjects { get; set; }

    /// <summary>Same rule as episodes: replaces; [] clears (stored as null); blanks dropped; names trimmed.</summary>
    [JsonPropertyName("guests")]
    public string[]? Guests { get; set; }

    /// <summary>Same as the episode edit API: sets the Reddit posted flag.</summary>
    [JsonPropertyName("posted")]
    public bool? Posted { get; set; }

    /// <summary>Same as the episode edit API: sets the flag; true → false also deletes the tweet.</summary>
    [JsonPropertyName("tweeted")]
    public bool? Tweeted { get; set; }

    /// <summary>
    /// Same as the episode edit API: true sets the legacy Bluesky posted flag (curator/manual mark); true → false
    /// deletes the Bluesky post and clears state only when the post is gone.
    /// </summary>
    [JsonPropertyName("blueskyPosted")]
    public bool? BlueskyPosted { get; set; }

    /// <summary>
    /// Backward-compat alias for <c>blueskyPosted: false</c>: true deletes the Bluesky post and clears state only
    /// when the post is gone.
    /// </summary>
    [JsonPropertyName("unBluesky")]
    public bool? UnBluesky { get; set; }

    /// <summary>
    /// Curator confirms the X post was deleted by hand (after an un-tweet that X quota blocked): clears the tweeted
    /// state and the stored tweet id without calling X. Idempotent (nothing tweeted: no change). Wins over
    /// <c>tweeted: false</c> in the same body, so it never triggers a delete.
    /// </summary>
    [JsonPropertyName("markUnTweeted")]
    public bool? MarkUnTweeted { get; set; }
}
