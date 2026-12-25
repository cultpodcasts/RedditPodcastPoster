using System.Text.Json.Serialization;
using Api.Dtos.Mapping;

namespace Api.Dtos;

/// <summary>Playable fields returned by the curator GET for a news report or TV-show episode.</summary>
public abstract class PlayableFieldsDto : IPlayableGuestFieldsDto
{
    [JsonPropertyName("id")]
    public Guid Id { get; set; }

    [JsonPropertyName("title")]
    public string Title { get; set; } = "";

    [JsonPropertyName("description")]
    public string Description { get; set; } = "";

    /// <summary>
    /// Driven by <c>CatalogueReleasePrecision</c>: <c>yyyy-MM-dd</c> for Date,
    /// or UTC <c>yyyy-MM-ddTHH:mm:ssZ</c> for DateTimeUtc (including midnight).
    /// Year precision (<c>yyyy</c>) is used by films (see <see cref="FilmDto"/>) and by news reports.
    /// </summary>
    [JsonPropertyName("release")]
    public string? Release { get; set; }

    /// <summary><c>h:mm:ss</c>.</summary>
    [JsonPropertyName("duration")]
    public string Duration { get; set; } = "";

    [JsonPropertyName("explicit")]
    public bool Explicit { get; set; }

    [JsonPropertyName("ignored")]
    public bool Ignored { get; set; }

    [JsonPropertyName("removed")]
    public bool Removed { get; set; }

    [JsonPropertyName("posted")]
    public bool Posted { get; set; }

    [JsonPropertyName("tweeted")]
    public bool Tweeted { get; set; }

    [JsonPropertyName("blueskyPosted")]
    public bool BlueskyPosted { get; set; }

    [JsonPropertyName("subjects")]
    public string[] Subjects { get; set; } = [];

    [JsonPropertyName("searchTerms")]
    public string? SearchTerms { get; set; }

    [JsonPropertyName("hashTag")]
    public string? HashTag { get; set; }

    [JsonPropertyName("language")]
    public string? Language { get; set; }

    /// <summary>Guest person names, as on episodes. Null when there are none.</summary>
    [JsonPropertyName("guests")]
    public string[]? Guests { get; set; }

    /// <summary>Resolved people for <see cref="Guests"/> (curator edit).</summary>
    [JsonPropertyName("guestPeople")]
    public IList<PersonDto>? GuestPeople { get; set; }

    /// <summary>People matched from title/description who are not already in <see cref="Guests"/>.</summary>
    [JsonPropertyName("guestSuggestions")]
    public IList<EpisodeDto.PersonMatch>? GuestSuggestions { get; set; }

    [JsonPropertyName("services")]
    public Dictionary<string, ServiceLinkDto>? Services { get; set; }

    /// <summary>Extra YouTube uploads, in display order; omitted when the item has none (RPP #1526).</summary>
    [JsonPropertyName("additionalYouTube")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public YouTubeAlternateDto[]? AdditionalYouTube { get; set; }
}
