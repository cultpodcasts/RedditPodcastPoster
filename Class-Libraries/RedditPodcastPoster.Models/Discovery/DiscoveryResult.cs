using System.Text.Json.Serialization;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Models.Converters;


namespace RedditPodcastPoster.Models.Discovery;

public class DiscoveryResult
{
    [JsonPropertyName("id")]
    [JsonPropertyOrder(10)]
    public Guid Id { get; set; } = Guid.NewGuid();

    [JsonPropertyName("episodeName")]
    [JsonPropertyOrder(20)]
    public string? EpisodeName { get; set; }

    [JsonPropertyName("showName")]
    [JsonPropertyOrder(30)]
    public string? ShowName { get; set; }

    [JsonPropertyName("released")]
    [JsonPropertyOrder(40)]
    public DateTime Released { get; set; }

    [JsonPropertyName("duration")]
    [JsonPropertyOrder(50)]
    public TimeSpan? Length { get; set; }

    [JsonPropertyName("showDescription")]
    [JsonPropertyOrder(60)]
    public string? ShowDescription { get; set; }

    [JsonPropertyName("episodeDescription")]
    [JsonPropertyOrder(70)]
    public string? Description { get; set; }

    [JsonPropertyName("state")]
    [JsonConverter(typeof(JsonStringEnumConverter))]
    [JsonPropertyOrder(80)]
    public DiscoveryResultState? State { get; set; } = null;

    [JsonPropertyName("urls")]
    [JsonPropertyOrder(90)]
    public DiscoveryResultUrls Urls { get; set; } = new();

    [JsonPropertyName("subjects")]
    [JsonPropertyOrder(100)]
    public IEnumerable<string> Subjects { get; set; } = [];

    /// <summary>
    /// Why each subject matched: the matched term (subject name, alias or associated subject)
    /// and the field it matched in. Ordered like <see cref="Subjects"/>: grouped per subject
    /// in the same sequence.
    /// <para>
    /// <c>null</c> means "not recorded": a historic document written before provenance existed
    /// (key missing or null in Cosmos). An empty collection means provenance was recorded and
    /// no subject had title/description evidence. Discovery always assigns a collection.
    /// </para>
    /// </summary>
    [JsonPropertyName("subjectMatches")]
    [JsonPropertyOrder(105)]
    public IEnumerable<PlayableSubjectMatch>? SubjectMatches { get; set; }

    [JsonPropertyName("youTubeViews")]
    [JsonPropertyOrder(110)]
    public ulong? YouTubeViews { get; set; }

    [JsonPropertyName("youTubeChannelMembers")]
    [JsonPropertyOrder(120)]
    public ulong? YouTubeChannelMembers { get; set; }

    [JsonPropertyName("containsSyntheticMedia")]
    [JsonPropertyOrder(125)]
    public bool? ContainsSyntheticMedia { get; set; }

    [JsonPropertyName("guests")]
    [JsonPropertyOrder(128)]
    public string[] Guests { get; set; } = [];

    [JsonPropertyName("imageUrl")]
    [JsonPropertyOrder(130)]
    public Uri? ImageUrl { get; set; }

    [JsonPropertyName("discoverService")]
    [JsonConverter(typeof(ItemConverterDecorator<JsonStringEnumConverter>))]
    [JsonPropertyOrder(140)]
    public DiscoverService[] Sources { get; set; } = [];

    [JsonPropertyName("enrichedTimeFromApple")]
    [JsonPropertyOrder(150)]
    public bool EnrichedTimeFromApple { get; set; }

    [JsonPropertyName("enrichedUrlFromSpotify")]
    [JsonPropertyOrder(160)]
    public bool EnrichedUrlFromSpotify { get; set; }

    /// <summary>YouTube channel id of the discovered show, when the discovery run recorded it.</summary>
    [JsonPropertyName("youTubeChannelId")]
    [JsonPropertyOrder(165)]
    public string? YouTubeChannelId { get; set; }

    /// <summary>Spotify show id of the discovered show, when the discovery run recorded it.</summary>
    [JsonPropertyName("spotifyId")]
    [JsonPropertyOrder(166)]
    public string? SpotifyId { get; set; }

    /// <summary>Apple podcast id of the discovered show, when the discovery run recorded it.</summary>
    [JsonPropertyName("appleId")]
    [JsonPropertyOrder(167)]
    public long? AppleId { get; set; }

    [JsonPropertyName("matchingPodcastIds")]
    [JsonPropertyOrder(170)]
    public Guid[] MatchingPodcastIds { get; set; } = [];

    [JsonPropertyName("acceptProbability")]
    [JsonPropertyOrder(180)]
    public float? AcceptProbability { get; set; }

    [JsonPropertyName("autoHidden")]
    [JsonPropertyOrder(190)]
    public bool AutoHidden { get; set; }

    /// <summary>
    /// Podcast (or catalogue parent) id stamped when this result was accepted during curation submit.
    /// Null until <c>MarkAsProcessed</c> / retry restamp.
    /// </summary>
    [JsonPropertyName("acceptedPodcastId")]
    [JsonPropertyOrder(200)]
    public Guid? AcceptedPodcastId { get; set; }

    /// <summary>
    /// Episode (or catalogue playable) id stamped when this result was accepted during curation submit.
    /// Null until <c>MarkAsProcessed</c> / retry restamp.
    /// </summary>
    [JsonPropertyName("acceptedEpisodeId")]
    [JsonPropertyOrder(210)]
    public Guid? AcceptedEpisodeId { get; set; }

    /// <summary>
    /// Error detail when <see cref="State"/> is <see cref="DiscoveryResultState.AcceptError"/>.
    /// Cleared on a successful restamp.
    /// </summary>
    [JsonPropertyName("acceptError")]
    [JsonPropertyOrder(220)]
    public string? AcceptError { get; set; }

    /// <summary>
    /// The staged submission this result became when submitStaging is on (S9, #1686): the discovery UI links it to
    /// Resume. Null for a result ingested immediately. Cleared on a restamp that is not staged.
    /// </summary>
    [JsonPropertyName("acceptedStagedSubmissionId")]
    [JsonPropertyOrder(230)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? AcceptedStagedSubmissionId { get; set; }

    /// <summary>
    /// A supervised submitter picked the card but it was not staged, for example because the link matches an episode
    /// already in the catalogue (#2253). The card stays open for a curator. Omitted otherwise.
    /// </summary>
    [JsonPropertyName("needsCurator")]
    [JsonPropertyOrder(240)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? NeedsCurator { get; set; }

    /// <summary>Already a staged submission, so no longer a card in the room.</summary>
    [JsonIgnore]
    public bool IsStaged => AcceptedStagedSubmissionId != null;
}