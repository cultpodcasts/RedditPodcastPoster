using System.Text.Json.Serialization;
using RedditPodcastPoster.Models.Converters;

namespace Api.Dtos;

public class DiscoveryResponse
{
    [JsonPropertyName("ids")]
    public required IEnumerable<Guid> Ids { get; set; }

    [JsonPropertyName("results")]
    public required IEnumerable<Item> Results { get; set; }

    [JsonPropertyName("hiddenCount")]
    public int HiddenCount { get; set; }

    /// <summary>Reports held for supervisor review. Their results are excluded from <see cref="Results"/>.</summary>
    [JsonPropertyName("awaitingReview")]
    public IEnumerable<DiscoveryAwaitingReviewDto> AwaitingReview { get; set; } = [];

    public class Item
    {
        [JsonPropertyName("id")]
        [JsonPropertyOrder(10)]
        public Guid Id { get; set; } = Guid.NewGuid();

        /// <summary>
        /// The report (one of <see cref="Ids"/>) that holds this card. Omitted where the card is already listed under
        /// its report, as on a held submission.
        /// </summary>
        [JsonPropertyName("reportId")]
        [JsonPropertyOrder(15)]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public Guid? ReportId { get; set; }

        [JsonPropertyName("episodeName")]
        [JsonPropertyOrder(20)]
        public string? EpisodeName { get; set; }

        [JsonPropertyName("showName")]
        [JsonPropertyOrder(30)]
        public string? ShowName { get; set; }

        [JsonPropertyName("episodeDescription")]
        [JsonPropertyOrder(40)]
        public string? Description { get; set; }

        [JsonPropertyName("showDescription")]
        [JsonPropertyOrder(41)]
        public string? ShowDescription { get; set; }

        [JsonPropertyName("released")]
        [JsonPropertyOrder(50)]
        public DateTime Released { get; set; }

        [JsonPropertyName("duration")]
        [JsonPropertyOrder(60)]
        public TimeSpan? Length { get; set; }

        [JsonPropertyName("urls")]
        [JsonPropertyOrder(70)]
        public DiscoveryResultUrlsDto Urls { get; set; } = new();

        [JsonPropertyName("subjects")]
        [JsonPropertyOrder(80)]
        public IEnumerable<string> Subjects { get; set; } = [];

        [JsonPropertyName("subjectMatches")]
        [JsonPropertyOrder(85)]
        /// <summary>
        /// Why each subject matched. <c>null</c> for historic results recorded before provenance
        /// existed (serialised as <c>"subjectMatches": null</c>); <c>[]</c> when recorded but empty.
        /// </summary>
        public IEnumerable<SubjectMatchDto>? SubjectMatches { get; set; }

        /// <summary>
        /// Advisory subjects suggested by the submitting agent (#1995), present only on a held submission's detail.
        /// Never applied to <see cref="Subjects"/>. Omitted when none.
        /// </summary>
        [JsonPropertyName("subjectSuggestions")]
        [JsonPropertyOrder(86)]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public IEnumerable<DiscoverySubjectSuggestionDto>? SubjectSuggestions { get; set; }

        /// <summary>The submitter's notes, on a held submission only; separate from supervisor comments.</summary>
        [JsonPropertyName("submitter")]
        [JsonPropertyOrder(87)]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public RedditPodcastPoster.Models.Discovery.DiscoverySubmitterItem? Submitter { get; set; }

        [JsonPropertyName("youTubeViews")]
        [JsonPropertyOrder(90)]
        public ulong? YouTubeViews { get; set; }

        [JsonPropertyName("youTubeChannelMembers")]
        [JsonPropertyOrder(100)]
        public ulong? YouTubeChannelMembers { get; set; }

        [JsonPropertyName("containsSyntheticMedia")]
        [JsonPropertyOrder(105)]
        public bool? ContainsSyntheticMedia { get; set; }

        [JsonPropertyName("guests")]
        [JsonPropertyOrder(108)]
        public string[] Guests { get; set; } = [];

        [JsonPropertyName("imageUrl")]
        [JsonPropertyOrder(110)]
        public Uri? ImageUrl { get; set; }

        [JsonPropertyName("discoverService")]
        [JsonConverter(typeof(ItemConverterDecorator<JsonStringEnumConverter>))]
        [JsonPropertyOrder(120)]
        public DiscoverService[] Sources { get; set; } = [];

        [JsonPropertyName("enrichedTimeFromApple")]
        [JsonPropertyOrder(130)]
        public bool EnrichedTimeFromApple { get; set; }

        [JsonPropertyName("enrichedUrlFromSpotify")]
        [JsonPropertyOrder(140)]
        public bool EnrichedUrlFromSpotify { get; set; }

        [JsonPropertyName("youTubeChannelId")]
        [JsonPropertyOrder(145)]
        public string? YouTubeChannelId { get; set; }

        [JsonPropertyName("spotifyId")]
        [JsonPropertyOrder(146)]
        public string? SpotifyId { get; set; }

        [JsonPropertyName("appleId")]
        [JsonPropertyOrder(147)]
        public long? AppleId { get; set; }

        [JsonPropertyName("matchingPodcasts")]
        [JsonPropertyOrder(150)]
        public MatchingPodcast[]? MatchingPodcasts { get; set; }

        [JsonPropertyName("acceptProbability")]
        [JsonPropertyOrder(160)]
        public float? AcceptProbability { get; set; }

        [JsonPropertyName("autoHidden")]
        [JsonPropertyOrder(170)]
        public bool AutoHidden { get; set; }

        /// <summary>A supervised submitter picked the card but it was not staged (#2253). Omitted otherwise.</summary>
        [JsonPropertyName("needsCurator")]
        [JsonPropertyOrder(175)]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public bool? NeedsCurator { get; set; }

        public enum DiscoverService
        {
            Spotify = 1,
            ListenNotes,
            YouTube,
            Taddy
        }

        public class MatchingPodcast
        {
            [JsonPropertyName("id")]
            public Guid Id { get; set; }

            [JsonPropertyName("name")]
            public required string Name { get; set; }

            [JsonPropertyName("visible")]
            public required bool IsVisible { get; set; }

            [JsonPropertyName("visibleEpisodes")]
            public required int VisibleEpisodes { get; set; }

            /// <summary>
            /// <c>NewsOrganisation</c> or <c>TvShow</c> when the channel belongs to a catalogue parent (then
            /// <see cref="VisibleEpisodes"/> counts its reports / episodes). Omitted for a podcast.
            /// </summary>
            [JsonPropertyName("kind")]
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            public string? Kind { get; set; }

            [JsonPropertyName("defaultSubject")]
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            public string? DefaultSubject { get; set; }

            [JsonPropertyName("language")]
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            public string? Language { get; set; }
        }
    }
}
