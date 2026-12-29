using System.Text.Json.Serialization;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Models.Cosmos;
using RedditPodcastPoster.Models.Services;
using RedditPodcastPoster.Models.YouTube;

namespace RedditPodcastPoster.Models.Films;

/// <summary>
/// Standalone made-as-film playable (no parent). ADR-0002 / epic S-001…S-002.
/// Platform presence is <see cref="Services"/> (URLs/images). Compact <see cref="YouTubeId"/>
/// is synced from <c>services.youtube.url</c> for search; no Spotify/Apple id members.
/// Canonical identity is <see cref="IFilmCanonical.ImdbId"/> (not a streaming service).
/// Release is year or calendar date — not a podcast-episode datetime.
/// Display name is <see cref="Publisher.Name"/> (JSON <c>name</c>) — no <see cref="IMediaProduction.Title"/>.
/// Description / Language / SearchTerms / HashTag come from <see cref="Publisher"/>
/// (satisfy <see cref="IPlayable"/> / <see cref="IPromotable"/>).
/// </summary>
[CosmosSelector(ModelType.Film)]
public sealed class Film : Publisher, IPlayable, ICatalogueYouTubeItem, IPromotable, IFilmCanonical
{
    public Film()
    {
        Id = Guid.NewGuid();
        ModelType = ModelType.Film;
    }

    /// <summary>
    /// Sets <see cref="Name"/> and a provisional, never-empty file key built from this constructor's own new
    /// <c>Id</c>. Setting <c>Id</c> in an object initializer afterwards does not update the key, and the key is not
    /// checked for uniqueness: code that saves a new item must set <c>FileKey</c> from <c>IFileKeyAllocator</c>.
    /// </summary>
    public Film(string name) : this()
    {
        Name = name;
        FileKey = FileKeyFactory.GetFilmFileKey(name, Id);
    }

    /// <summary>
    /// UTC instant this film was created (#1929). Set once on every create path (<see cref="CatalogueCreated"/>),
    /// never rewritten, carried by a move. Null on rows created before it existed: never posted on an Apple URL.
    /// </summary>
    [JsonPropertyName("created")]
    [JsonPropertyOrder(3)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DateTime? Created { get; set; }

    /// <summary>
    /// The history of changes (#1937). Empty until a writer exists, omitted from the document while null, and never
    /// published.
    /// </summary>
    [JsonPropertyName("auditLog")]
    [JsonPropertyOrder(900)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<AuditRecord>? AuditLog { get; set; }

    [JsonIgnore]
    public AuditCarry? MovedFrom { get; private set; }

    /// <summary>A method rather than a setter, so no mapper or test fixture fills it in by itself.</summary>
    public void SetMovedFrom(AuditCarry? carry) => MovedFrom = carry;

    private CatalogueRelease? _release;

    [JsonPropertyName("release")]
    [JsonPropertyOrder(30)]
    public CatalogueRelease? Release
    {
        get => _release;
        set
        {
            _release = value;
            ReleaseSort = value?.ToSortUtc() ?? default;
        }
    }

    /// <summary>
    /// UTC sort key; synced from <see cref="Release"/>. Private set — use <see cref="SetRelease"/>.
    /// </summary>
    [JsonPropertyName("releaseSort")]
    [JsonPropertyOrder(31)]
    public DateTime ReleaseSort { get; private set; }

    [JsonPropertyName("duration")]
    [JsonPropertyOrder(32)]
    public TimeSpan Length { get; set; }

    [JsonPropertyName("explicit")]
    [JsonPropertyOrder(33)]
    public bool Explicit { get; set; }

    [JsonPropertyName("posted")]
    [JsonPropertyOrder(40)]
    public bool Posted { get; set; }

    /// <summary>Legacy Cosmos flag (<c>tweeted</c>). Prefer <see cref="TweetPost"/> for a new post.</summary>
    [JsonPropertyName("tweeted")]
    [JsonPropertyOrder(41)]
    public bool? OldTweeted { get; set; }

    /// <summary>Id of the X post made for this film. See <see cref="Playable.TweetPost"/>.</summary>
    [JsonPropertyName("tweetPost")]
    [JsonPropertyOrder(41)]
    public string? TweetPost { get; set; }

    /// <summary>Why this film must not be posted to X. See <see cref="Playable.TweetSkipReason"/>.</summary>
    [JsonPropertyName("tweetSkipReason")]
    [JsonPropertyOrder(411)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TweetSkipReason { get; set; }

    /// <summary>Reads <c>tweetId</c> from the short-lived #1218 shape. Never written back.</summary>
    [JsonPropertyName("tweetId")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? LegacyTweetId
    {
        get => null;
        set
        {
            if (string.IsNullOrWhiteSpace(TweetPost) && !string.IsNullOrWhiteSpace(value))
            {
                TweetPost = value;
            }
        }
    }

    [JsonIgnore]
    public bool Tweeted =>
        OldTweeted == true || !string.IsNullOrWhiteSpace(TweetPost) ||
        !string.IsNullOrWhiteSpace(TweetSkipReason);

    /// <summary>
    /// Legacy Cosmos flag (<c>bluesky</c>). Curator/manual mark via the change API may set this true;
    /// a real network post should store <see cref="BlueskyPost"/> instead.
    /// </summary>
    [JsonPropertyName("bluesky")]
    [JsonPropertyOrder(42)]
    public bool? OldBlueskyPosted { get; set; }

    [JsonPropertyName("blueskyPost")]
    [JsonPropertyOrder(43)]
    public string? BlueskyPost { get; set; }

    [JsonIgnore]
    public bool BlueskyPosted =>
        OldBlueskyPosted == true || !string.IsNullOrWhiteSpace(BlueskyPost);

    [JsonPropertyName("ignored")]
    [JsonPropertyOrder(44)]
    public bool Ignored { get; set; }

    [JsonPropertyName("subjects")]
    [JsonPropertyOrder(70)]
    public List<string> Subjects { get; set; } = [];

    [JsonPropertyName("removedSubjects")]
    [JsonPropertyOrder(71)]
    public List<string> RemovedSubjects { get; set; } = [];

    [JsonPropertyName("matches")]
    [JsonPropertyOrder(72)]
    public List<PlayableSubjectMatch> Matches { get; set; } = [];

    /// <summary>IMDb title id (<c>tt…</c>) for this film. Omitted when unknown.</summary>
    [JsonPropertyName("imdbId")]
    [JsonPropertyOrder(143)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ImdbId { get; set; }

    /// <summary>TMDB id for this film. Omitted when unknown. Films have no TheTVDB id.</summary>
    [JsonPropertyName("tmdbId")]
    [JsonPropertyOrder(142)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? TmdbId { get; set; }

    [JsonPropertyName("services")]
    [JsonPropertyOrder(151)]
    public Dictionary<string, ServiceLink>? Services { get; set; }

    /// <summary>
    /// Compact YouTube video id. Synced from <c>services.youtube.url</c> on catalogue edits
    /// so Azure Search can project <c>youtubeId</c>. No Spotify/Apple id members.
    /// </summary>
    private string? _youTubeId;

    [JsonPropertyName("youTubeId")]
    [JsonPropertyOrder(152)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? YouTubeId
    {
        get => _youTubeId;
        set => _youTubeId = string.IsNullOrWhiteSpace(value) ? null : value;
    }

    /// <summary>
    /// Trailers, teasers and clips of this film, in display order. Omitted when there are none.
    /// Each one is a whole video of its own, unlike <see cref="Services"/>, which holds one link per platform.
    /// </summary>
    [JsonPropertyName("trailers")]
    [JsonPropertyOrder(153)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<FilmTrailer>? Trailers { get; set; }

    /// <summary>
    /// Extra YouTube uploads of this film (RPP #1411), in display order. The primary upload stays on
    /// <c>services.youtube</c> / <see cref="YouTubeId"/>. Omitted when there are none.
    /// </summary>
    [JsonPropertyName("additionalYouTube")]
    [JsonPropertyOrder(154)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<YouTubeAlternate>? AdditionalYouTube { get; set; }

    [JsonPropertyName("guests")]
    [JsonPropertyOrder(160)]
    public string[]? Guests { get; set; }

    /// <summary>
    /// Image from the film's identity (TMDB backdrop, else poster). Omitted when unknown. The search document uses it
    /// only when no streaming service has an image (RPP #1430).
    /// </summary>
    [JsonPropertyName("image")]
    [JsonPropertyOrder(161)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Uri? Image { get; set; }

    /// <summary>
    /// Other titles the film is known by (original, alternative and translated titles), searchable in site search.
    /// Filled from TMDB when never set (null); a curator may edit them. [] means a curator cleared them or TMDB had none, and is not filled again, unless a later PATCH changes the IMDb or TMDB id and does not send alternativeTitles.
    /// Omitted when never set (RPP #1431).
    /// </summary>
    [JsonPropertyName("alternativeTitles")]
    [JsonPropertyOrder(162)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? AlternativeTitles { get; set; }

    public void SetRelease(CatalogueRelease? release) => Release = release;

    /// <summary>True when a trailer came from the episode with this id.</summary>
    public bool HasTrailer(Guid episodeId) => Trailers?.Any(trailer => trailer.Id == episodeId) == true;

    /// <summary>Same curator subject rule as <see cref="Playable.ApplyUserSubjects"/>.</summary>
    public bool ApplyUserSubjects(IEnumerable<string> newSubjects)
    {
        var (changed, subjects) = CuratorSubjects.Apply(Subjects, RemovedSubjects, Matches, newSubjects);
        Subjects = subjects;
        return changed;
    }

    public void ClearBlueskyPostState()
    {
        BlueskyPost = null;
        OldBlueskyPosted = null;
    }

    public void ClearTweetState()
    {
        OldTweeted = null;
        TweetPost = null;
        TweetSkipReason = null;
    }
}
