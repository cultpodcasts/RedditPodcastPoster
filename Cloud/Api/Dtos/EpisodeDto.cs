using System.Text.Json.Serialization;
using Api.Contracts;
using Api.Dtos.Mapping;

namespace Api.Dtos;

/// <summary>
/// Curate/admin episode JSON. Flat projection — does not inherit domain Episode.
/// </summary>
[ExportContract]
public class EpisodeDto : IPlayableKindDto, IPlayableGuestFieldsDto
{
    /// <summary><c>Episode</c>, <c>NewsReport</c>, <c>TvShowEpisode</c> or <c>Film</c>.</summary>
    [JsonPropertyName("contentKind")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonPropertyOrder(300)]
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public ContentKindDto? ContentKind { get; set; }

    /// <summary>Podcast, news organisation or TV show id; null for a film.</summary>
    [JsonPropertyName("parentId")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonPropertyOrder(301)]
    public Guid? ParentId { get; set; }

    /// <summary>Podcast, news organisation or TV show name; null for a film.</summary>
    [JsonPropertyName("parentName")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonPropertyOrder(302)]
    public string? ParentName { get; set; }

    /// <summary>Site route segment: the parent name, or a film's own name.</summary>
    [JsonPropertyName("slug")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonPropertyOrder(303)]
    public string? Slug { get; set; }

    /// <summary>Site path with the kind's short id, e.g. <c>/news/{slug}/{shortId}</c>.</summary>
    [JsonPropertyName("path")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonPropertyOrder(304)]
    public string? Path { get; set; }

    /// <summary>The news organisation that owns the episode's parent podcast (ADR 0008). Omitted otherwise.</summary>
    [JsonPropertyName("newsOrganisationId")]
    [JsonPropertyOrder(306)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? NewsOrganisationId { get; set; }

    /// <summary>Name of <see cref="NewsOrganisationId"/>. Omitted with it.</summary>
    [JsonPropertyName("newsOrganisationName")]
    [JsonPropertyOrder(307)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? NewsOrganisationName { get; set; }

    [JsonPropertyName("id")]
    [JsonPropertyOrder(1)]
    public Guid Id { get; set; }

    [JsonPropertyName("podcastId")]
    [JsonPropertyOrder(2)]
    public Guid PodcastId { get; set; }

    [JsonPropertyName("podcastName")]
    [JsonPropertyOrder(30)]
    public string PodcastName { get; set; } = "";

    [JsonPropertyName("title")]
    [JsonPropertyOrder(10)]
    public string Title { get; set; } = "";

    [JsonPropertyName("displayTitle")]
    [JsonPropertyOrder(32)]
    public string DisplayTitle { get; set; } = "";

    [JsonPropertyName("description")]
    [JsonPropertyOrder(20)]
    public string Description { get; set; } = "";

    [JsonPropertyName("displayDescription")]
    [JsonPropertyOrder(41)]
    public string DisplayDescription { get; set; } = "";

    [JsonPropertyName("release")]
    [JsonPropertyOrder(31)]
    public DateTime Release { get; set; }

    /// <summary>
    /// #2024: true when a news report's release is only a year (<see cref="Release"/> is then 1 January of it), so a
    /// client shows the year alone. Omitted otherwise (never <c>false</c>).
    /// </summary>
    [JsonPropertyName("releaseYearOnly")]
    [JsonPropertyOrder(305)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? ReleaseYearOnly { get; set; }

    [JsonPropertyName("duration")]
    [JsonPropertyOrder(33)]
    public TimeSpan Length { get; set; }

    [JsonPropertyName("explicit")]
    [JsonPropertyOrder(34)]
    public bool Explicit { get; set; }

    [JsonPropertyName("posted")]
    [JsonPropertyOrder(40)]
    public bool Posted { get; set; }

    [JsonPropertyName("tweeted")]
    [JsonPropertyOrder(42)]
    public bool Tweeted { get; set; }

    [JsonPropertyName("bluesky")]
    [JsonPropertyOrder(43)]
    public bool? BlueskyPosted { get; set; }

    [JsonPropertyName("ignored")]
    [JsonPropertyOrder(44)]
    public bool Ignored { get; set; }

    [JsonPropertyName("removed")]
    [JsonPropertyOrder(45)]
    public bool Removed { get; set; }

    /// <summary>
    /// #1484: <c>"AwaitingApproval"</c> or <c>"Rejected"</c> on an episode held for curator approval (a split-off);
    /// absent means approved (every ordinary episode, and a split-off once approved).
    /// </summary>
    [JsonPropertyName("approvalStatus")]
    [JsonPropertyOrder(451)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public ApprovalStatusDto? ApprovalStatus { get; set; }

    [JsonPropertyName("lang")]
    [JsonPropertyOrder(46)]
    public string? Language { get; set; }

    [JsonPropertyName("spotifyId")]
    [JsonPropertyOrder(50)]
    public string SpotifyId { get; set; } = "";

    [JsonPropertyName("appleId")]
    [JsonPropertyOrder(51)]
    public long? AppleId { get; set; }

    [JsonPropertyName("youTubeId")]
    [JsonPropertyOrder(52)]
    public string YouTubeId { get; set; } = "";

    [JsonPropertyName("ids")]
    [JsonPropertyOrder(53)]
    public EpisodeIdsDto? Ids { get; set; }

    [JsonPropertyName("urls")]
    [JsonPropertyOrder(60)]
    public ServiceUrlsDto Urls { get; set; } = new();

    [JsonPropertyName("subjects")] // pragma: allowlist secret
    [JsonPropertyOrder(70)]
    public List<string> Subjects { get; set; } = []; // pragma: allowlist secret

    [JsonPropertyName("removedSubjects")] // pragma: allowlist secret
    [JsonPropertyOrder(71)]
    public List<string> RemovedSubjects { get; set; } = []; // pragma: allowlist secret

    [JsonPropertyName("matches")]
    [JsonPropertyOrder(72)]
    public List<SubjectMatchDto> Matches { get; set; } = [];

    [JsonPropertyName("searchTerms")]
    [JsonPropertyOrder(80)]
    public string? SearchTerms { get; set; }

    [JsonPropertyName("hashTag")]
    [JsonPropertyOrder(81)]
    public string? HashTag { get; set; }

    [JsonPropertyName("images")]
    [JsonPropertyOrder(150)]
    public EpisodeImagesDto? Images { get; set; }

    [JsonPropertyName("services")]
    [JsonPropertyOrder(151)]
    public Dictionary<string, ServiceLinkDto>? Services { get; set; }

    /// <summary>Extra YouTube uploads, in display order; omitted when the episode has none (RPP #1526).</summary>
    [JsonPropertyName("additionalYouTube")]
    [JsonPropertyOrder(153)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public YouTubeAlternateDto[]? AdditionalYouTube { get; set; }

    [JsonPropertyName("guests")]
    [JsonPropertyOrder(160)]
    public string[]? Guests { get; set; }

    [JsonPropertyName("youTubePodcast")]
    [JsonPropertyOrder(200)]
    public bool YouTubePodcast { get; set; }

    [JsonPropertyName("spotifyPodcast")]
    [JsonPropertyOrder(201)]
    public bool SpotifyPodcast { get; set; }

    [JsonPropertyName("applePodcast")]
    [JsonPropertyOrder(202)]
    public bool ApplePodcast { get; set; }

    [JsonPropertyName("releaseAuthority")]
    [JsonConverter(typeof(JsonStringEnumConverter))]
    [JsonPropertyOrder(210)]
    public ServiceDto? ReleaseAuthority { get; set; }

    [JsonPropertyName("primaryPostService")]
    [JsonConverter(typeof(JsonStringEnumConverter))]
    [JsonPropertyOrder(211)]
    public ServiceDto? PrimaryPostService { get; set; }

    [JsonPropertyName("image")]
    [JsonPropertyOrder(250)]
    public Uri? Image { get; set; }

    /// <summary>Other titles a film is known by (RPP #1431). Omitted for other kinds.</summary>
    [JsonPropertyName("alternativeTitles")]
    [JsonPropertyOrder(251)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string[]? AlternativeTitles { get; set; }

    /// <summary>
    /// RPP #1500: true when a curator removed this episode's image, so the site shows no art rather than the YouTube
    /// thumbnail. Omitted otherwise (never <c>false</c>). Read-only: set and cleared by image edits, not by this field.
    /// Same name, order and omission as <see cref="PublicEpisodeDto.ImageRemoved"/>.
    /// </summary>
    [JsonPropertyName("imageRemoved")]
    [JsonPropertyOrder(252)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? ImageRemoved { get; set; }

    /// <summary>
    /// True when a curator answered that this episode stays a podcast episode (#2195). Omitted otherwise. Set and
    /// cleared by the keep-as-podcast routes, not by this field.
    /// </summary>
    [JsonPropertyName("keepAsPodcast")]
    [JsonPropertyOrder(253)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? KeepAsPodcast { get; set; }

    /// <summary>Resolved people for <see cref="Guests"/> (curator edit).</summary>
    [JsonPropertyName("guestPeople")]
    [JsonPropertyOrder(270)]
    public IList<PersonDto>? GuestPeople { get; set; }

    /// <summary>People matched from title/description who are not already in <see cref="Guests"/>.</summary>
    [JsonPropertyName("guestSuggestions")]
    [JsonPropertyOrder(271)]
    public IList<PersonMatch>? GuestSuggestions { get; set; }

    public class PersonMatch
    {
        [JsonPropertyName("person")]
        public required PersonDto Person { get; set; }

        [JsonPropertyName("matchResults")]
        public required MatchResult[] MatchResults { get; set; }
    }

    public class MatchResult
    {
        [JsonPropertyName("term")]
        public required string Term { get; set; }

        [JsonPropertyName("matches")]
        public required int Matches { get; set; }
    }
}
