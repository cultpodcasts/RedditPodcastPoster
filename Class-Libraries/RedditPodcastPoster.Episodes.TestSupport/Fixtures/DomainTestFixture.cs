using AutoFixture;
using AutoFixture.Dsl;
using RedditPodcastPoster.Episodes.Adapters.Inputs;
using RedditPodcastPoster.Episodes.Matching;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.Podcasts;

namespace RedditPodcastPoster.Episodes.TestSupport.Fixtures;

/// <summary>
/// Shared AutoFixture wrapper for episode-domain business-rule tests.
/// Owns specimen customizations and scenario-shaped factory helpers.
/// <para>
/// <b>Specimen contract</b> — default catalogue/resolved-item builders produce platform-realistic
/// IDs, URLs, and releases. Tests trust these defaults unless a rule asserts an exact release or a
/// relationship between two releases (same-calendar-date backfill, cross-platform offset, delayed publishing).
/// </para>
/// <list type="table">
/// <listheader><term>Entity</term><description>Release / ID / URL</description></listheader>
/// <item><term>Spotify catalogue / resolved</term>
/// <description>Date-only midnight UTC (<see cref="UtcDateDaysAgo"/>); 22-char base62 id;
/// <c>open.spotify.com/episode/{id}</c></description></item>
/// <item><term>Apple catalogue / resolved</term>
/// <description>Full UTC datetime with non-midnight time-of-day (fixture-generated day offset and
/// publish time); long numeric id ≥13 digits; <c>podcasts.apple.com/.../id{id}</c></description></item>
/// <item><term>YouTube catalogue / resolved</term>
/// <description>Full UTC datetime with non-midnight time-of-day (fixture-generated day offset and
/// publish time); 11-char id; <c>youtube.com/watch?v={id}</c></description></item>
/// </list>
/// Use <see cref="CreateMidnightUtcStoredEpisode"/> plus
/// <see cref="CreateYouTubeCatalogueEpisodeSameDayAs"/> / <see cref="CreateAppleCatalogueEpisodeSameDayAs"/>
/// for same-calendar-date merge probes.
/// </summary>
public sealed class DomainTestFixture
{
  /// <summary>Today at midnight UTC.</summary>
  public static DateTime UtcToday => DateTime.UtcNow.Date;

  /// <summary>Midnight UTC on a day <paramref name="days"/> before today.</summary>
  public static DateTime UtcDaysAgo(int days) => UtcToday.AddDays(-days);

  /// <summary>
  /// Midnight UTC on a day <paramref name="days"/> before today.
  /// Use for date-only platforms (Spotify catalogue) — never combine with a time-of-day.
  /// </summary>
  public static DateTime UtcDateDaysAgo(int days) => UtcToday.AddDays(-days);

  /// <summary>Midnight UTC on a day <paramref name="days"/> after today.</summary>
  public static DateTime UtcDaysFromNow(int days) => UtcToday.AddDays(days);

  /// <summary>
  /// UTC datetime on a day offset from today with an explicit time-of-day.
  /// For Apple and YouTube releases only — Spotify catalogue has no time component.
  /// </summary>
  public static DateTime UtcAtTime(int daysOffset, TimeSpan timeOfDay) =>
    UtcToday.AddDays(daysOffset).Add(timeOfDay);

  /// <summary>Combines a date-only stored release with an explicit UTC time-of-day.</summary>
  public static DateTime SameCalendarDateWithTime(DateTime dateOnlyRelease, TimeSpan timeOfDay) =>
    dateOnlyRelease.Date.Add(timeOfDay);

  /// <summary>Default negative YouTubePublicationOffset for negative-delay scenarios (~33½ days).</summary>
  public static long DefaultNegativeYouTubePublishingDelayTicks =>
    TimeSpan.FromDays(-33).Add(TimeSpan.FromHours(-12)).Ticks;

  /// <summary>Spotify catalogue release N calendar days after a YouTube publish date.</summary>
  public static DateTime SpotifyCatalogueReleaseDaysAfterYouTube(
    DateTime youTubeRelease,
    int calendarDaysAfter) =>
    youTubeRelease.Date.AddDays(calendarDaysAfter);

  /// <summary>
  /// Apple or YouTube audio release with full UTC time-of-day, positioned so YouTube enrichment
  /// is due in two hours (still inside a positive <paramref name="publishingDelay"/> window).
  /// </summary>
  public static DateTime AudioReleaseStillInsideDelayedPublishingWindow(TimeSpan publishingDelay) =>
    DateTime.UtcNow.Subtract(publishingDelay).AddHours(2);

  /// <summary>
  /// Apple or YouTube audio release with full UTC time-of-day, positioned so the delayed-publishing
  /// window expired two hours ago (recently expired for second-pass enrichment).
  /// </summary>
  public static DateTime AudioReleaseRecentlyExpiredDelayedPublishing(TimeSpan publishingDelay) =>
    DateTime.UtcNow.Subtract(publishingDelay).AddHours(-2);

  /// <summary>
  /// Maps an "N hours before now" intent to a Spotify date-only catalogue release. Steps back extra
  /// calendar days when midnight UTC flooring would still leave the episode inside the window.
  /// </summary>
  public static DateTime SpotifyCatalogueReleaseHoursAgoRespectingDateOnly(
    int hoursAgo,
    TimeSpan publishingDelay)
  {
    var dateOnlyRelease = DateTime.UtcNow.AddHours(-hoursAgo).Date;
    while (dateOnlyRelease.Add(publishingDelay) > DateTime.UtcNow)
      dateOnlyRelease = dateOnlyRelease.AddDays(-1);

    return dateOnlyRelease;
  }

  /// <summary>
  /// Date-only Spotify catalogue release still inside a positive
  /// <paramref name="publishingDelay"/> window at any time of day.
  /// </summary>
  public static DateTime SpotifyCatalogueReleaseStillInsideDelayedPublishingWindow(
    TimeSpan publishingDelay)
  {
    var dateOnlyRelease = UtcToday;
    while (dateOnlyRelease.Add(publishingDelay) <= DateTime.UtcNow)
      dateOnlyRelease = dateOnlyRelease.AddDays(1);

    return dateOnlyRelease;
  }

  /// <summary>
  /// Date-only Spotify catalogue release in the recently-expired delayed-publishing band
  /// (window expired, still within the evaluation threshold).
  /// </summary>
  public static DateTime SpotifyCatalogueReleaseRecentlyExpiredDelayedPublishing(
    TimeSpan publishingDelay)
  {
    var dateOnlyRelease = UtcToday.Subtract(publishingDelay).Date;
    while (dateOnlyRelease.Add(publishingDelay) > DateTime.UtcNow)
      dateOnlyRelease = dateOnlyRelease.AddDays(-1);

    return dateOnlyRelease;
  }

  private static readonly string[] TitleFillerWords = ["The", "A", "An"];

  /// <summary>
  /// Word-level title variant for fuzzy matching probes (platform catalogue wording drift).
  /// Applies one deterministic transform — replace a word, drop/add a filler, or swap adjacent words —
  /// so the variant differs by words, not just characters. Pair with
  /// <see cref="CreateShortTitle"/> or <see cref="CreateTitle"/> (5+ words) for reliable
  /// WeightedRatio ≥ 70 against production matchers.
  /// </summary>
  public static string CreateFuzzyTitleVariant(string title)
  {
    var words = title.Split(' ', StringSplitOptions.RemoveEmptyEntries);
    if (words.Length == 0)
      return "Episode Special Interview";

    var hash = GetTitleVariantHash(title);
    return (hash % 4) switch
    {
      0 => ReplaceOneTitleWord(words, hash),
      1 => DropOneTitleWord(words, hash),
      2 => AddTitleFillerWord(words, hash),
      _ => SwapAdjacentTitleWords(words, hash)
    };
  }

  /// <summary>
  /// Word-level title variant with an explicit transform. Use in matrix / theory-based fuzzy tests
  /// to exercise each edit strategy against production matchers without depending on the input
  /// title's hash. Pair with <see cref="CreateShortTitle"/> or <see cref="CreateTitle"/> (5+ words).
  /// </summary>
  public static string CreateFuzzyTitleVariant(string title, FuzzyTitleVariantStrategy strategy)
  {
    var words = title.Split(' ', StringSplitOptions.RemoveEmptyEntries);
    if (words.Length == 0)
      return "Episode Special Interview";

    var hash = GetTitleVariantHash(title);
    return strategy switch
    {
      FuzzyTitleVariantStrategy.ReplaceWord => ReplaceOneTitleWord(words, hash),
      FuzzyTitleVariantStrategy.DropWord => DropOneTitleWord(words, hash),
      FuzzyTitleVariantStrategy.AddFillerWord => AddTitleFillerWord(words, hash),
      FuzzyTitleVariantStrategy.SwapAdjacentWords => SwapAdjacentTitleWords(words, hash),
      _ => throw new ArgumentOutOfRangeException(nameof(strategy), strategy, null)
    };
  }

  private static int GetTitleVariantHash(string title) =>
    StringComparer.OrdinalIgnoreCase.GetHashCode(title);

  private static string ReplaceOneTitleWord(string[] words, int hash)
  {
    var wordIndex = Math.Abs(hash) % words.Length;
    var current = words[wordIndex];
    var candidates = TitleWords
      .Where(w => !string.Equals(w, current, StringComparison.OrdinalIgnoreCase))
      .Where(w => !words.Any(existing =>
        string.Equals(existing, w, StringComparison.OrdinalIgnoreCase)))
      .Where(w => Math.Abs(w.Length - current.Length) <= 3)
      .ToList();

    if (candidates.Count == 0)
      return DropOneTitleWord(words, hash);

    var replacement = candidates[Math.Abs(hash / words.Length) % candidates.Count];
    words[wordIndex] = FormatTitleWord(replacement);
    return string.Join(' ', words);
  }

  private static string DropOneTitleWord(string[] words, int hash)
  {
    if (words.Length <= 1)
      return AddTitleFillerWord(words, hash);

    var dropIndex = words.Length >= 3
      ? 1 + Math.Abs(hash) % (words.Length - 2)
      : 1;
    return string.Join(' ', words.Where((_, i) => i != dropIndex));
  }

  private static string AddTitleFillerWord(string[] words, int hash)
  {
    var filler = TitleFillerWords[Math.Abs(hash) % TitleFillerWords.Length];
    if (string.Equals(words[0], filler, StringComparison.OrdinalIgnoreCase))
      return string.Join(' ', words.Concat([filler]));

    return string.Join(' ', new[] { filler }.Concat(words));
  }

  private static string SwapAdjacentTitleWords(string[] words, int hash)
  {
    if (words.Length < 2)
      return AddTitleFillerWord(words, hash);

    var swapIndex = Math.Abs(hash) % (words.Length - 1);
    (words[swapIndex], words[swapIndex + 1]) = (words[swapIndex + 1], words[swapIndex]);
    return string.Join(' ', words);
  }

  private static string FormatTitleWord(string word) =>
    char.ToUpperInvariant(word[0]) + word[1..].ToLowerInvariant();

  /// <summary>
  /// Single-character typo within an alphabetic word for fuzzy title matching probes.
  /// Substitutes one letter in the longest word (length ≥ 4); assumes word-based input from
  /// <see cref="CreateTitle"/>.
  /// </summary>
  public static string CreateTypoTitleVariant(string title)
  {
    var words = title.Split(' ', StringSplitOptions.RemoveEmptyEntries);
    var wordIndex = -1;
    var maxLen = 0;
    for (var i = 0; i < words.Length; i++)
    {
      var letterCount = words[i].Count(char.IsLetter);
      if (letterCount >= 4 && words[i].Length > maxLen)
      {
        maxLen = words[i].Length;
        wordIndex = i;
      }
    }

    if (wordIndex < 0)
    {
      if (title.Length < 4)
        return title + "x";
      var mid = title.Length / 2;
      var replacement = title[mid] == 'a' ? 'e' : 'a';
      return title[..mid] + replacement + title[(mid + 1)..];
    }

    var word = words[wordIndex];
    var charIndex = word.Length / 2;
    while (charIndex < word.Length && !char.IsLetter(word[charIndex]))
      charIndex++;
    if (charIndex >= word.Length)
      charIndex = Math.Max(0, word.Length / 2);

    var c = word[charIndex];
    var typoChar = c switch
    {
      'a' => 'e',
      'A' => 'E',
      'e' => 'a',
      'E' => 'A',
      _ => char.IsUpper(c) ? char.ToUpperInvariant((char)(c + 1)) : (char)(c + 1)
    };

    words[wordIndex] = word[..charIndex] + typoChar + word[(charIndex + 1)..];
    return string.Join(' ', words);
  }

  private static readonly string[] TitleWords =
  [
    "Episode", "Interview", "Story", "History", "Culture", "Science", "Politics",
    "Music", "Film", "Book", "Review", "Deep", "Dive", "Special", "Live",
    "Discussion", "Analysis", "Behind", "Scenes", "Future", "Past", "Truth",
    "Mystery", "Journey", "World", "Life", "Death", "Love", "War", "Peace",
    "America", "Europe", "Ancient", "Modern", "True", "Hidden", "Secret",
    "Lost", "Found", "Great", "Dark", "Light", "New", "Old", "First", "Last"
  ];

  private readonly Fixture _fixture;

  public DomainTestFixture()
  {
    _fixture = new Fixture();
    CustomizeFixture();
  }

  /// <summary>Production-like Spotify episode ID for generic tests (22-char base62).</summary>
  public string CreateSpotifyId() => CreateSpotifyIdSpecimen(_fixture);

  /// <summary>Production-like Apple episode ID for generic tests (≥13 digits).</summary>
  public long CreateAppleId() => CreateAppleIdSpecimen(_fixture);

  /// <summary>Production-like YouTube video ID for generic tests (11 chars).</summary>
  public string CreateYouTubeId() => CreateYouTubeIdSpecimen(_fixture);

  /// <summary>
  /// Production-like video-host id: letters, digits, hyphen, underscore; length 12; always includes hyphen and underscore.
  /// </summary>
  public string CreateBcVideoId() => CreateBcVideoIdSpecimen(_fixture);

  /// <summary>Realistic episode duration (1–120 minutes).</summary>
  public TimeSpan CreateDuration() => CreateDurationSpecimen(_fixture);

  /// <summary>Realistic episode-style title from random English words (2–7 words).</summary>
  public string CreateTitle() => CreateTitleSpecimen(_fixture);

  /// <summary>Episode-style title with an explicit word count.</summary>
  public string CreateTitle(int wordCount) => CreateTitleSpecimen(_fixture, wordCount);

  /// <summary>Short episode title (5–10 words).</summary>
  public string CreateShortTitle() =>
    CreateTitleSpecimen(_fixture, 5 + Math.Abs(_fixture.Create<int>()) % 6);

  /// <summary>Long episode title (11–25 words).</summary>
  public string CreateLongTitle() =>
    CreateTitleSpecimen(_fixture, 11 + Math.Abs(_fixture.Create<int>()) % 15);

  /// <summary>
  /// Random title that does not occur (case-insensitively) within <paramref name="text"/>.
  /// Use when a second generated title must not be a substring of another title or marketing
  /// string — <see cref="CreateTitle()"/> draws from a small word list and can otherwise overlap.
  /// </summary>
  public string CreateTitleNotContainedIn(string text)
  {
    for (var attempt = 0; attempt < 100; attempt++)
    {
      var candidate = CreateTitle();
      if (!text.Contains(candidate, StringComparison.OrdinalIgnoreCase))
        return candidate;
    }

    throw new InvalidOperationException($"Could not generate a title not contained in '{text}'.");
  }

  /// <summary>
  /// Random title that produces zero title evidence against <paramref name="text"/> in
  /// <see cref="CatalogueMatchScorer"/> (neither equals-or-contains nor fuzzy-matches).
  /// Use when a test asserts zero-title-evidence behaviour and <see cref="CreateTitleNotContainedIn"/>
  /// could still trigger fuzzy matching on the small word list.
  /// </summary>
  public string CreateTitleWithNoCatalogueTitleEvidenceAgainst(string text)
  {
    var release = UtcDateDaysAgo(2);
    var probe = new Episode { Title = text, ReleaseUtc = release };
    var spotifyId = CreateSpotifyId();
    for (var attempt = 0; attempt < 200; attempt++)
    {
      var candidate = CreateTitle();
      if (EpisodeTitleMatch.EqualsOrContains(candidate, text) ||
          EpisodeTitlePartMarkers.Conflict(text, candidate))
        continue;
      var item = new Episode { Title = candidate, ReleaseUtc = release };
      EpisodeServicePresence.SetSpotifyIdentity(item, spotifyId);
      if (CatalogueMatchScorer.Score(probe, item) == 0)
        return candidate;
    }

    throw new InvalidOperationException(
      $"Could not generate a title with zero catalogue title evidence against '{text}'.");
  }

  /// <summary>UTC time-of-day with non-midnight seconds (Apple/YouTube publish times).</summary>
  public TimeSpan CreateNonMidnightTimeOfDay() => CreateNonMidnightTimeOfDaySpecimen(_fixture);

  /// <summary>YouTube channel ID (UC prefix + 22 chars).</summary>
  public string CreateYouTubeChannelId() =>
    "UC" + CreateRandomString(_fixture, YouTubeIdAlphabet, 22);

  /// <summary>YouTube playlist ID (PL prefix + 32 chars).</summary>
  public string CreateYouTubePlaylistId() =>
    "PL" + CreateRandomString(_fixture, YouTubeIdAlphabet, 32);

  /// <summary>Random Guid for generic test identity (podcast/episode ids not asserted).</summary>
  public Guid CreateGuid() => _fixture.Create<Guid>();

  /// <summary>IMDb title id for generic catalogue identity tests: <c>tt</c> + 8 digits.</summary>
  public string CreateImdbId() => "tt" + (10_000_000 + Math.Abs(_fixture.Create<int>() % 90_000_000));

  /// <summary>TMDB id for generic catalogue identity tests (positive).</summary>
  public int CreateTmdbId() => 1 + Math.Abs(_fixture.Create<int>() % 1_000_000_000);

  /// <summary>TheTVDB id for generic catalogue identity tests (positive).</summary>
  public long CreateTvdbId() => 1 + Math.Abs(_fixture.Create<int>() % 1_000_000_000);

  public Uri DefaultSpotifyUrl(string spotifyEpisodeId) =>
    new($"https://open.spotify.com/episode/{spotifyEpisodeId}");

  public Uri DefaultYouTubeUrl(string youTubeId) =>
    new($"https://www.youtube.com/watch?v={youTubeId}");

  public Uri DefaultAppleUrl(long appleId) =>
    new($"https://podcasts.apple.com/us/podcast/episode/id{appleId}");

  public Uri DefaultSpotifyImage(string spotifyId) =>
    new($"https://i.scdn.co/image/test-{spotifyId}");

  public Uri DefaultYouTubeImage(string youTubeId) =>
    new($"https://i.ytimg.com/vi/{youTubeId}/hqdefault.jpg");

  public Uri DefaultAppleImage(long appleId) =>
    new($"https://example.com/apple-art-{appleId}.jpg");

  public SpotifyCatalogueInputBuilder BuildSpotifyCatalogueInput() =>
    new(_fixture);

  /// <summary>
  /// Spotify catalogue release is date-only; any time-of-day is floored to midnight UTC.
  /// </summary>
  public SpotifyCatalogueInput CreateSpotifyCatalogueInput(
    Action<SpotifyCatalogueInputBuilder>? configure = null)
  {
    var builder = BuildSpotifyCatalogueInput();
    configure?.Invoke(builder);
    return builder.Create();
  }

  public AppleCatalogueInputBuilder BuildAppleCatalogueInput() =>
    new(_fixture);

  public AppleCatalogueInput CreateAppleCatalogueInput(
    Action<AppleCatalogueInputBuilder>? configure = null)
  {
    var builder = BuildAppleCatalogueInput();
    configure?.Invoke(builder);
    return builder.Create();
  }

  public YouTubeCatalogueInputBuilder BuildYouTubeCatalogueInput() =>
    new(_fixture);

  public YouTubeCatalogueInput CreateYouTubeCatalogueInput(
    Action<YouTubeCatalogueInputBuilder>? configure = null)
  {
    var builder = BuildYouTubeCatalogueInput();
    configure?.Invoke(builder);
    return builder.Create();
  }

  public ResolvedSpotifyItemInputBuilder BuildResolvedSpotifyItemInput() =>
    new(_fixture);

  /// <summary>
  /// Spotify resolved-item release is date-only; any time-of-day is floored to midnight UTC.
  /// </summary>
  public ResolvedSpotifyItemInput CreateResolvedSpotifyItemInput(
    Action<ResolvedSpotifyItemInputBuilder>? configure = null)
  {
    var builder = BuildResolvedSpotifyItemInput();
    configure?.Invoke(builder);
    return builder.Create();
  }

  public ResolvedAppleItemInputBuilder BuildResolvedAppleItemInput() =>
    new(_fixture);

  public ResolvedAppleItemInput CreateResolvedAppleItemInput(
    Action<ResolvedAppleItemInputBuilder>? configure = null)
  {
    var builder = BuildResolvedAppleItemInput();
    configure?.Invoke(builder);
    return builder.Create();
  }

  public ResolvedYouTubeItemInputBuilder BuildResolvedYouTubeItemInput() =>
    new(_fixture);

  public ResolvedYouTubeItemInput CreateResolvedYouTubeItemInput(
    Action<ResolvedYouTubeItemInputBuilder>? configure = null)
  {
    var builder = BuildResolvedYouTubeItemInput();
    configure?.Invoke(builder);
    return builder.Create();
  }

  public IFixture Auto => _fixture;

  public IPostprocessComposer<T> Build<T>() => _fixture.Build<T>();

  public T Create<T>() => _fixture.Create<T>();

  public Podcast CreatePodcast(Action<Podcast>? customize = null)
  {
    var podcast = new Podcast
    {
      Id = Guid.NewGuid(),
      Name = _fixture.Create<string>(),
      SpotifyId = string.Empty,
      YouTubeChannelId = string.Empty,
      YouTubePlaylistId = string.Empty
    };
    customize?.Invoke(podcast);
    return podcast;
  }

  public Podcast CreateSpotifyPrimaryPodcast(string spotifyShowId, Guid? id = null) =>
    CreatePodcast(p =>
    {
      if (id.HasValue)
        p.Id = id.Value;
      p.Name = "Spotify-primary podcast";
      p.SpotifyId = spotifyShowId;
      p.ReleaseAuthority = Service.Spotify;
    });

  /// <summary>Podcast with Apple release authority (<see cref="Podcast.ReleaseAuthority"/> = <see cref="Service.Apple"/>).</summary>
  public Podcast CreateAppleReleaseAuthorityPodcast(
    long applePodcastId,
    string? spotifyShowId = null,
    long? youTubePublicationOffsetTicks = null,
    Guid? id = null) =>
    CreatePodcast(p =>
    {
      if (id.HasValue)
        p.Id = id.Value;
      p.Name = "Apple release authority podcast";
      p.ReleaseAuthority = Service.Apple;
      p.AppleId = applePodcastId;
      p.SpotifyId = spotifyShowId ?? CreateSpotifyId();
      p.YouTubeChannelId = CreateYouTubeChannelId();
      if (youTubePublicationOffsetTicks.HasValue)
        p.YouTubePublicationOffset = youTubePublicationOffsetTicks.Value;
    });

  /// <summary>Podcast with YouTube release authority (<see cref="Podcast.ReleaseAuthority"/> = <see cref="Service.YouTube"/>).</summary>
  public Podcast CreateYouTubeReleaseAuthorityPodcast(
    string channelId,
    long youTubePublicationOffsetTicks,
    string? spotifyShowId = null,
    Guid? id = null) =>
    CreatePodcast(p =>
    {
      if (id.HasValue)
        p.Id = id.Value;
      p.Name = "YouTube release authority podcast";
      p.ReleaseAuthority = Service.YouTube;
      p.YouTubeChannelId = channelId;
      p.YouTubePublicationOffset = youTubePublicationOffsetTicks;
      p.SpotifyId = spotifyShowId ?? string.Empty;
    });

  /// <summary>
  /// YouTube release authority podcast with negative <see cref="Podcast.YouTubePublicationOffset"/>
  /// (negative publishing delay scenario).
  /// </summary>
  public Podcast CreateYouTubeReleaseAuthorityPodcastWithNegativeDelay(
    long? youTubePublicationOffsetTicks = null,
    string? spotifyShowId = null) =>
    CreateYouTubeReleaseAuthorityPodcast(
      CreateYouTubeChannelId(),
      youTubePublicationOffsetTicks ?? DefaultNegativeYouTubePublishingDelayTicks,
      spotifyShowId ?? CreateSpotifyId());

  public Episode CreateEpisode(Action<Episode>? customize = null)
  {
    var episode = new Episode
    {
      Id = Guid.NewGuid(),
      PodcastId = Guid.NewGuid(),
      Title = CreateTitle(),
      Description = _fixture.Create<string>(),
      ReleaseUtc = UtcDaysAgo(_fixture.Create<int>() % 365 + 1),
      Length = TimeSpan.FromMinutes(_fixture.Create<int>() % 120 + 1),
      Images = new EpisodeImages(),
      Subjects = []
    };
    customize?.Invoke(episode);
    return episode;
  }

  public Episode CreateStoredEpisode(Podcast podcast, Action<Episode>? customize = null) =>
    CreateEpisode(e =>
    {
      e.PodcastId = podcast.Id;
      customize?.Invoke(e);
    });

  /// <summary>Stored episode with YouTube identity only (no Spotify/Apple).</summary>
  public Episode CreateStoredEpisodeWithYouTubeOnly(
    Podcast podcast,
    DateTime? release = null,
    TimeSpan? length = null,
    string? title = null)
  {
    var youTubeId = CreateYouTubeId();
    return CreateStoredEpisode(podcast, e =>
    {
      if (title is not null)
        e.Title = title;
      e.ReleaseUtc = release ?? UtcAtTime(-30, CreateNonMidnightTimeOfDay());
      e.Length = length ?? CreateDuration();
      EpisodeServicePresence.SetYouTubeIdentity(e, youTubeId);
      EpisodeServicePresence.Upsert(e, ServiceKeys.YouTube, DefaultYouTubeUrl(youTubeId), null);
    });
  }

  /// <summary>Stored episode with Spotify identity only (no YouTube/Apple).</summary>
  public Episode CreateStoredEpisodeWithSpotifyOnly(
    Podcast podcast,
    DateTime? release = null,
    TimeSpan? length = null,
    string? title = null)
  {
    var spotifyId = CreateSpotifyId();
    return CreateStoredEpisode(podcast, e =>
    {
      if (title is not null)
        e.Title = title;
      e.ReleaseUtc = release ?? UtcAtTime(-2, CreateNonMidnightTimeOfDay());
      e.Length = length ?? CreateDuration();
      EpisodeServicePresence.SetSpotifyIdentity(e, spotifyId);
      EpisodeServicePresence.Upsert(e, ServiceKeys.Spotify, DefaultSpotifyUrl(spotifyId), null);
    });
  }

  /// <summary>Stored episode with both YouTube and Spotify identities.</summary>
  public Episode CreateStoredEpisodeWithYouTubeAndSpotify(
    Podcast podcast,
    string? spotifyId = null,
    string? youTubeId = null,
    DateTime? release = null,
    TimeSpan? length = null,
    string? title = null)
  {
    var sid = spotifyId ?? CreateSpotifyId();
    var yid = youTubeId ?? CreateYouTubeId();
    return CreateStoredEpisode(podcast, e =>
    {
      if (title is not null)
        e.Title = title;
      e.ReleaseUtc = release ?? UtcAtTime(-30, CreateNonMidnightTimeOfDay());
      e.Length = length ?? CreateDuration();
      EpisodeServicePresence.SetYouTubeIdentity(e, yid);
      EpisodeServicePresence.SetSpotifyIdentity(e, sid);
      EpisodeServicePresence.Upsert(e, ServiceKeys.YouTube, DefaultYouTubeUrl(yid), null);
      EpisodeServicePresence.Upsert(e, ServiceKeys.Spotify, DefaultSpotifyUrl(sid), null);
    });
  }

  /// <summary>
  /// YouTube-only stored row plus Spotify catalogue incoming shaped for YouTube release authority
  /// cross-platform matching (ReleaseAuthority = Service.YouTube).
  /// </summary>
  public (Episode Stored, Episode Incoming, string SpotifyId) CreateCrossPlatformYouTubeReleaseAuthorityPair(
    Podcast podcast,
    int youTubeReleaseDaysAgo = 30,
    int spotifyDaysAfterYouTube = 28,
    bool fuzzyTitleVariant = true)
  {
    var youTubeRelease = UtcAtTime(-youTubeReleaseDaysAgo, CreateNonMidnightTimeOfDay());
    var spotifyRelease = SpotifyCatalogueReleaseDaysAfterYouTube(youTubeRelease, spotifyDaysAfterYouTube);
    var storedLength = CreateDuration();
    var incomingLength = storedLength + TimeSpan.FromMinutes(3);
    var storedTitle = CreateShortTitle();
    var incomingTitle = fuzzyTitleVariant ? CreateFuzzyTitleVariant(storedTitle) : storedTitle;

    var stored = CreateStoredEpisodeWithYouTubeOnly(
      podcast,
      youTubeRelease,
      storedLength,
      storedTitle);
    var spotifyInput = CreateSpotifyCatalogueInput(b => b
      .WithTitle(incomingTitle)
      .WithRelease(spotifyRelease)
      .WithDuration(incomingLength));
    var incoming = CreateSpotifyCatalogueEpisode(b => b
      .WithSpotifyId(spotifyInput.SpotifyId)
      .WithTitle(incomingTitle)
      .WithSpotifyUrl(spotifyInput.SpotifyUrl)
      .WithRelease(spotifyRelease)
      .WithDuration(incomingLength));

    return (stored, incoming, spotifyInput.SpotifyId);
  }

  /// <summary>
  /// YouTube-only stored row plus Apple catalogue incoming shaped for YouTube release authority
  /// cross-platform matching (ReleaseAuthority = Service.YouTube).
  /// </summary>
  public (Episode Stored, Episode Incoming, long AppleId) CreateCrossPlatformYouTubeReleaseAuthorityApplePair(
    Podcast podcast,
    int youTubeReleaseDaysAgo = 30,
    int appleDaysAfterYouTube = 28,
    bool fuzzyTitleVariant = true)
  {
    var youTubeRelease = UtcAtTime(-youTubeReleaseDaysAgo, CreateNonMidnightTimeOfDay());
    var appleRelease = SpotifyCatalogueReleaseDaysAfterYouTube(youTubeRelease, appleDaysAfterYouTube);
    var storedLength = CreateDuration();
    var incomingLength = storedLength + TimeSpan.FromMinutes(3);
    var storedTitle = CreateShortTitle();
    var incomingTitle = fuzzyTitleVariant ? CreateFuzzyTitleVariant(storedTitle) : storedTitle;

    var stored = CreateStoredEpisodeWithYouTubeOnly(
      podcast,
      youTubeRelease,
      storedLength,
      storedTitle);
    var appleInput = CreateAppleCatalogueInput(b => b
      .WithTitle(incomingTitle)
      .WithRelease(appleRelease)
      .WithDuration(incomingLength));
    var incoming = CreateAppleCatalogueEpisode(b => b
      .WithAppleId(appleInput.AppleId)
      .WithTitle(incomingTitle)
      .WithRelease(appleRelease)
      .WithDuration(incomingLength));

    return (stored, incoming, appleInput.AppleId);
  }

  /// <summary>
  /// Stored YouTube row and Spotify incoming with weak catalogue-day release alignment (±5 day band)
  /// and similar duration, but NOT delay-aligned and with clearly different titles.
  /// Scoring must not reach the cross-platform match threshold (#869 false-positive shape).
  /// </summary>
  public (Episode Stored, Episode Incoming) CreateNegativeDelayNonMatchingPair(Podcast podcast)
  {
    var delay = podcast.YouTubePublishingDelay();
    var youTubeRelease = UtcAtTime(-40, TimeSpan.FromHours(15));
    var expectedAudioRelease = youTubeRelease - delay;
    // Five calendar days off expected audio — outside ±3d near-delay proximity and ±1d full
    // align, still inside ±5 catalogue-day tolerance for release strategies. Scoring must not
    // reach the cross-platform match threshold (#869 false-positive shape).
    var incomingRelease = expectedAudioRelease.Date.AddDays(5);
    var storedLength = CreateDuration();
    var incomingLength = storedLength - TimeSpan.FromSeconds(5);

    var stored = CreateStoredEpisodeWithYouTubeOnly(
      podcast,
      youTubeRelease,
      storedLength,
      "Alpha market briefing on early catalogue drift signals");
    stored.Description =
      "Alpha-only show notes about market briefing mechanics and catalogue drift telemetry.";
    var incoming = CreateSpotifyCatalogueEpisode(b => b
      .WithTitle("Omega wellness interview about unrelated guest journeys")
      .WithDescription(
        "Omega-only wellness interview notes about guest journeys with no shared phrasing.")
      .WithRelease(incomingRelease)
      .WithDuration(incomingLength));

    return (stored, incoming);
  }

  /// <summary>
  /// YouTube-authority podcast with a large negative publication offset (~31.5d): YouTube publishes
  /// first; Spotify/Apple arrive early within that configured delay (~13d later) with durations in
  /// the cross-platform band. Titles may diverge (pre-rename) or match (post-rename); descriptions
  /// are shared either way for description-confidence scoring.
  /// </summary>
  public (Episode Stored, Episode Incoming, string SpotifyId) CreateYouTubeAuthorityNegativeOffsetEarlyAudioPair(
    Podcast podcast,
    bool matchingTitles)
  {
    podcast.YouTubePublicationOffset = TimeSpan.FromDays(-31).Add(TimeSpan.FromHours(-12)).Ticks;
    var youTubeRelease = new DateTime(2026, 7, 1, 15, 21, 27, DateTimeKind.Utc);
    var audioRelease = new DateTime(2026, 7, 14, 13, 0, 0, DateTimeKind.Utc);
    var youTubeLength = TimeSpan.FromMinutes(81) + TimeSpan.FromSeconds(50);
    var audioLength = TimeSpan.FromMinutes(85) + TimeSpan.FromSeconds(10);
    const string youTubeTitlePreRename =
      "The Neighborhood Scheme: Shocking Truth About Wellness Influencer Networks";
    const string audioTitle =
      "She Spent a Fortune in a Wellness Scheme with a Guest: New parenthood and a decade lost";
    const string sharedDescription =
      "A long-form interview covering recruitment into a high-control group, isolation from family, " +
      "and the lasting impact of coercive spiritual authority after leaving the community.";

    var stored = CreateStoredEpisodeWithYouTubeOnly(
      podcast,
      youTubeRelease,
      youTubeLength,
      matchingTitles ? audioTitle : youTubeTitlePreRename);
    stored.Description = sharedDescription;
    var spotifyInput = CreateSpotifyCatalogueInput(b => b
      .WithTitle(audioTitle)
      .WithDescription(sharedDescription)
      .WithRelease(audioRelease)
      .WithDuration(audioLength));
    var incoming = CreateSpotifyCatalogueEpisode(b => b
      .WithSpotifyId(spotifyInput.SpotifyId)
      .WithTitle(audioTitle)
      .WithDescription(sharedDescription)
      .WithSpotifyUrl(spotifyInput.SpotifyUrl)
      .WithRelease(audioRelease)
      .WithDuration(audioLength));

    return (stored, incoming, spotifyInput.SpotifyId);
  }

  /// <summary>
  /// YouTube-only stored + Apple incoming with delay-aligned releases, duration within five minutes,
  /// and disjoint marketing titles. Scoring should merge without title confidence.
  /// </summary>
  public (Episode Stored, Episode Incoming, long AppleId) CreateNegativeDelayAlignedDivergentTitlePair(
    Podcast podcast)
  {
    var delay = podcast.YouTubePublishingDelay();
    var youTubeRelease = UtcAtTime(-40, TimeSpan.FromHours(14));
    var appleRelease = youTubeRelease - delay;
    var storedLength = TimeSpan.FromMinutes(62) + TimeSpan.FromSeconds(38);
    var incomingLength = storedLength - TimeSpan.FromSeconds(1);
    const string youTubeTitle =
      "The Neighborhood Scheme: Shocking Truth About Wellness Influencer Networks";
    const string appleTitle =
      "She Spent a Fortune in a Wellness Scheme with a Guest: New parenthood and a decade lost";

    var stored = CreateStoredEpisodeWithYouTubeOnly(
      podcast,
      youTubeRelease,
      storedLength,
      youTubeTitle);
    var appleInput = CreateAppleCatalogueInput(b => b
      .WithTitle(appleTitle)
      .WithRelease(appleRelease)
      .WithDuration(incomingLength));
    var incoming = CreateAppleCatalogueEpisode(b => b
      .WithAppleId(appleInput.AppleId)
      .WithTitle(appleTitle)
      .WithRelease(appleRelease)
      .WithDuration(incomingLength));

    return (stored, incoming, appleInput.AppleId);
  }


  /// <summary>
  /// YouTube-only stored + Spotify incoming with delay-aligned releases, duration within five minutes,
  /// and disjoint marketing titles. Scoring should merge without title confidence.
  /// </summary>
  public (Episode Stored, Episode Incoming, string SpotifyId) CreateNegativeDelayAlignedDivergentTitleSpotifyPair(
    Podcast podcast)
  {
    var delay = podcast.YouTubePublishingDelay();
    var youTubeRelease = UtcAtTime(-40, TimeSpan.FromHours(14));
    var spotifyRelease = youTubeRelease - delay;
    var storedLength = TimeSpan.FromMinutes(62) + TimeSpan.FromSeconds(38);
    var incomingLength = storedLength - TimeSpan.FromSeconds(1);
    const string youTubeTitle =
      "The Neighborhood Scheme: Shocking Truth About Wellness Influencer Networks";
    const string spotifyTitle =
      "She Spent a Fortune in a Wellness Scheme with a Guest: New parenthood and a decade lost";

    var stored = CreateStoredEpisodeWithYouTubeOnly(
      podcast,
      youTubeRelease,
      storedLength,
      youTubeTitle);
    var spotifyInput = CreateSpotifyCatalogueInput(b => b
      .WithTitle(spotifyTitle)
      .WithRelease(spotifyRelease)
      .WithDuration(incomingLength));
    var incoming = CreateSpotifyCatalogueEpisode(b => b
      .WithSpotifyId(spotifyInput.SpotifyId)
      .WithTitle(spotifyTitle)
      .WithSpotifyUrl(spotifyInput.SpotifyUrl)
      .WithRelease(spotifyRelease)
      .WithDuration(incomingLength));

    return (stored, incoming, spotifyInput.SpotifyId);
  }
  public SpotifyCatalogueInput CreateSpotifyCatalogueInputDaysAfterYouTubeRelease(
    DateTime youTubeRelease,
    int calendarDaysAfter,
    Action<SpotifyCatalogueInputBuilder>? configure = null)
  {
    var release = SpotifyCatalogueReleaseDaysAfterYouTube(youTubeRelease, calendarDaysAfter);
    return CreateSpotifyCatalogueInput(b =>
    {
      b.WithRelease(release);
      configure?.Invoke(b);
    });
  }

  public (Episode YouTubeOnly, Episode AppleOnly) CreateAmbiguousMatchStoredEpisodes(
    Podcast podcast,
    DateTime release,
    TimeSpan length,
    string? sharedTitle = null)
  {
    var title = sharedTitle ?? CreateTitle();
    var youTubeId = CreateYouTubeId();
    var appleId = CreateAppleId();
    var youTubeOnly = CreateStoredEpisode(podcast, e =>
    {
      e.Title = title;
      e.ReleaseUtc = release;
      e.Length = length;
      EpisodeServicePresence.SetYouTubeIdentity(e, youTubeId);
      EpisodeServicePresence.Upsert(e, ServiceKeys.YouTube, DefaultYouTubeUrl(youTubeId), null);
    });
    var appleOnly = CreateStoredEpisode(podcast, e =>
    {
      e.Title = title;
      e.ReleaseUtc = release;
      e.Length = length;
      EpisodeServicePresence.SetAppleIdentity(e, appleId);
      EpisodeServicePresence.Upsert(e, ServiceKeys.Apple, DefaultAppleUrl(appleId), null);
    });
    return (youTubeOnly, appleOnly);
  }

  public Episode CreateAmbiguousMatchSpotifyIncoming(
    DateTime release,
    TimeSpan length,
    string? sharedTitle = null)
  {
    var title = sharedTitle ?? CreateTitle();
    var spotifyId = CreateSpotifyId();
    return CreateSpotifyCatalogueEpisode(
      spotifyId,
      title,
      DefaultSpotifyUrl(spotifyId),
      release,
      length);
  }

  public Episode CreatePositiveDelayAudioStoredEpisode(
    Podcast podcast,
    DateTime? audioRelease = null,
    TimeSpan? length = null) =>
    CreateStoredEpisode(podcast, e =>
    {
      e.ReleaseUtc = audioRelease ?? UtcDaysAgo(_fixture.Create<int>() % 365 + 1);
      e.Length = length ?? CreateDuration();
      var spotifyId = CreateSpotifyId();
      EpisodeServicePresence.SetSpotifyIdentity(e, spotifyId);
      EpisodeServicePresence.Upsert(e, ServiceKeys.Spotify, DefaultSpotifyUrl(spotifyId), null);
    });

  public Episode CreateMidnightUtcSpotifyStoredEpisode(
    Podcast podcast,
    DateTime dateOnlyRelease,
    string? title = null,
    TimeSpan? length = null) =>
    CreateMidnightUtcStoredEpisode(podcast, dateOnlyRelease, title, length);

  /// <summary>Stored row with midnight UTC release (Spotify id/url for merge probes).</summary>
  public Episode CreateMidnightUtcStoredEpisode(
    Podcast podcast,
    DateTime dateOnlyRelease,
    string? title = null,
    TimeSpan? length = null) =>
    CreateStoredEpisode(podcast, e =>
    {
      e.ReleaseUtc = dateOnlyRelease;
      var spotifyId = CreateSpotifyId();
      EpisodeServicePresence.SetSpotifyIdentity(e, spotifyId);
      EpisodeServicePresence.Upsert(e, ServiceKeys.Spotify, DefaultSpotifyUrl(spotifyId), null);
      if (title is not null)
        e.Title = title;
      if (length is not null)
        e.Length = length.Value;
    });

  public YouTubeCatalogueInput CreateYouTubeCatalogueInputSameDayAs(
    Episode stored,
    TimeSpan? timeOfDay = null,
    Action<YouTubeCatalogueInputBuilder>? configure = null)
  {
    var release = SameCalendarDateWithTime(
      stored.ReleaseUtc,
      timeOfDay ?? CreateNonMidnightTimeOfDaySpecimen(_fixture));
    return CreateYouTubeCatalogueInput(b =>
    {
      b.WithRelease(release);
      configure?.Invoke(b);
    });
  }

  public Episode CreateYouTubeCatalogueEpisodeSameDayAs(
    Episode stored,
    TimeSpan? timeOfDay = null,
    Action<YouTubeCatalogueInputBuilder>? configure = null)
  {
    var input = CreateYouTubeCatalogueInputSameDayAs(stored, timeOfDay, configure);
    return Episode.FromYouTube(
      input.YouTubeId,
      input.Title,
      input.Description,
      input.Duration,
      false,
      input.Release,
      input.YouTubeUrl,
      input.Image);
  }

  public AppleCatalogueInput CreateAppleCatalogueInputSameDayAs(
    Episode stored,
    TimeSpan? timeOfDay = null,
    Action<AppleCatalogueInputBuilder>? configure = null)
  {
    var release = SameCalendarDateWithTime(
      stored.ReleaseUtc,
      timeOfDay ?? CreateNonMidnightTimeOfDaySpecimen(_fixture));
    return CreateAppleCatalogueInput(b =>
    {
      b.WithRelease(release);
      configure?.Invoke(b);
    });
  }

  public Episode CreateAppleCatalogueEpisodeSameDayAs(
    Episode stored,
    TimeSpan? timeOfDay = null,
    Action<AppleCatalogueInputBuilder>? configure = null)
  {
    var input = CreateAppleCatalogueInputSameDayAs(stored, timeOfDay, configure);
    return Episode.FromApple(
      input.AppleId,
      input.Title,
      input.Description,
      input.Duration,
      false,
      input.Release,
      input.AppleUrl,
      input.Image);
  }

  public EpisodeBuilder BuildEpisode() => new(this);

  public Episode CreateSubmittedViaSpotifyUrlOnly(
    Uri spotifyUrl,
    string title = "Reddit post title",
    DateTime? release = null,
    Guid? podcastId = null,
    Guid? episodeId = null) =>
    CreateEpisode(e =>
    {
      if (episodeId.HasValue)
        e.Id = episodeId.Value;
      e.PodcastId = podcastId ?? Guid.NewGuid();
      e.Title = title;
      e.ReleaseUtc = release ?? DateTime.UtcNow.Date;
      EpisodeServicePresence.Upsert(e, ServiceKeys.Spotify, spotifyUrl, null);
    });

  public Episode CreateSpotifyCatalogueEpisode(
    Action<SpotifyCatalogueInputBuilder>? configure = null)
  {
    var input = CreateSpotifyCatalogueInput(configure);
    return Episode.FromSpotify(
      input.SpotifyId,
      input.Title,
      input.Description,
      input.Duration,
      false,
      input.Release,
      input.SpotifyUrl,
      input.Image);
  }

  public Episode CreateSpotifyCatalogueEpisode(
    string spotifyId,
    string? title = null,
    Uri? spotifyUrl = null,
    DateTime? release = null,
    TimeSpan? length = null,
    string? description = null,
    Uri? image = null)
  {
    var input = CreateSpotifyCatalogueInput(b =>
    {
      b.WithSpotifyId(spotifyId);
      if (title is not null)
        b.WithTitle(title);
      if (spotifyUrl is not null)
        b.WithSpotifyUrl(spotifyUrl);
      if (release is null)
        b.WithRelease(DomainTestFixture.CreateSpotifyReleaseSpecimen(_fixture));
      if (length is not null)
        b.WithDuration(length.Value);
      if (description is not null)
        b.WithDescription(description);
      if (image is not null)
        b.WithImage(image);
    });
    return Episode.FromSpotify(
      input.SpotifyId,
      input.Title,
      input.Description,
      input.Duration,
      false,
      release ?? input.Release,
      input.SpotifyUrl,
      input.Image);
  }

  public Episode CreateYouTubeCatalogueEpisode(
    Action<YouTubeCatalogueInputBuilder>? configure = null)
  {
    var input = CreateYouTubeCatalogueInput(configure);
    return Episode.FromYouTube(
      input.YouTubeId,
      input.Title,
      input.Description,
      input.Duration,
      false,
      input.Release,
      input.YouTubeUrl,
      input.Image);
  }

  public Episode CreateYouTubeCatalogueEpisode(
    string youTubeId,
    string? title = null,
    DateTime? release = null,
    TimeSpan? length = null,
    string? description = null,
    Uri? youTubeUrl = null,
    Uri? image = null)
  {
    var input = CreateYouTubeCatalogueInput(b =>
    {
      b.WithYouTubeId(youTubeId);
      if (title is not null)
        b.WithTitle(title);
      if (release is not null)
        b.WithRelease(release.Value);
      if (length is not null)
        b.WithDuration(length.Value);
      if (description is not null)
        b.WithDescription(description);
      if (youTubeUrl is not null)
        b.WithYouTubeUrl(youTubeUrl);
      if (image is not null)
        b.WithImage(image);
    });
    return Episode.FromYouTube(
      input.YouTubeId,
      input.Title,
      input.Description,
      input.Duration,
      false,
      input.Release,
      input.YouTubeUrl,
      input.Image);
  }

  public Episode CreateAppleCatalogueEpisode(
    Action<AppleCatalogueInputBuilder>? configure = null)
  {
    var input = CreateAppleCatalogueInput(configure);
    return Episode.FromApple(
      input.AppleId,
      input.Title,
      input.Description,
      input.Duration,
      false,
      input.Release,
      input.AppleUrl,
      input.Image);
  }

  public Episode CreateAppleCatalogueEpisode(
    long appleId,
    string? title = null,
    DateTime? release = null,
    TimeSpan? length = null,
    string? description = null,
    Uri? appleUrl = null)
  {
    var input = CreateAppleCatalogueInput(b =>
    {
      b.WithAppleId(appleId);
      if (title is not null)
        b.WithTitle(title);
      if (release is not null)
        b.WithRelease(release.Value);
      if (length is not null)
        b.WithDuration(length.Value);
      if (description is not null)
        b.WithDescription(description);
      if (appleUrl is not null)
        b.WithAppleUrl(appleUrl);
    });
    return Episode.FromApple(
      input.AppleId,
      input.Title,
      input.Description,
      input.Duration,
      false,
      input.Release,
      input.AppleUrl,
      input.Image);
  }

  private void CustomizeFixture()
  {
    _fixture.Register(() => new Uri($"https://example.com/{_fixture.Create<Guid>()}"));
    _fixture.Customize<Podcast>(composer => composer.FromFactory(() => CreatePodcast()));
    _fixture.Customize<Episode>(composer => composer.FromFactory(() => CreateEpisode()));
    _fixture.Customize<SpotifyCatalogueInput>(composer => composer.FromFactory(
      () => BuildSpotifyCatalogueInput().Create()));
    _fixture.Customize<AppleCatalogueInput>(composer => composer.FromFactory(
      () => BuildAppleCatalogueInput().Create()));
    _fixture.Customize<YouTubeCatalogueInput>(composer => composer.FromFactory(
      () => BuildYouTubeCatalogueInput().Create()));
    _fixture.Customize<ResolvedSpotifyItemInput>(composer => composer.FromFactory(
      () => BuildResolvedSpotifyItemInput().Create()));
    _fixture.Customize<ResolvedAppleItemInput>(composer => composer.FromFactory(
      () => BuildResolvedAppleItemInput().Create()));
    _fixture.Customize<ResolvedYouTubeItemInput>(composer => composer.FromFactory(
      () => BuildResolvedYouTubeItemInput().Create()));
  }

  private const string Base62 =
    "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz";

  private const string YouTubeIdAlphabet =
    "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-_";

  internal static string CreateTitleSpecimen(Fixture fixture, int? wordCount = null)
  {
    var count = wordCount ?? Math.Abs(fixture.Create<int>()) % 6 + 2;
    count = Math.Clamp(count, 1, 25);
    var words = new string[count];
    for (var i = 0; i < count; i++)
      words[i] = TitleWords[Math.Abs(fixture.Create<int>()) % TitleWords.Length];
    return FormatTitleWords(words);
  }

  private static string FormatTitleWords(IReadOnlyList<string> words) =>
    string.Join(' ', words.Select(FormatTitleWord));

  internal static string CreateSpotifyIdSpecimen(Fixture fixture) =>
    CreateRandomString(fixture, Base62, 22);

  internal static string CreateSpotifyShowIdSpecimen(Fixture fixture) =>
    CreateRandomString(fixture, Base62, 22);

  internal static long CreateAppleIdSpecimen(Fixture fixture) =>
    Math.Abs(fixture.Create<long>()) % 9_000_000_000_000L + 1_000_000_000_000L;

  internal static string CreateYouTubeIdSpecimen(Fixture fixture) =>
    CreateRandomString(fixture, YouTubeIdAlphabet, 11);

  internal static string CreateBcVideoIdSpecimen(Fixture fixture)
  {
    const string alnum = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789";
    var body = CreateRandomString(fixture, alnum, 10);
    return $"{body[..4]}-{body[4..7]}_{body[7..]}";
  }

  internal static TimeSpan CreateDurationSpecimen(Fixture fixture) =>
    TimeSpan.FromMinutes(fixture.Create<int>() % 120 + 1);

  internal static DateTime CreateSpotifyReleaseSpecimen(Fixture fixture) =>
    UtcDateDaysAgo(fixture.Create<int>() % 365 + 1);

  internal static DateTime CreateAppleReleaseSpecimen(Fixture fixture) =>
    UtcAtTime(-(fixture.Create<int>() % 365 + 1), CreateNonMidnightTimeOfDaySpecimen(fixture));

  internal static DateTime CreateYouTubeReleaseSpecimen(Fixture fixture) =>
    UtcAtTime(-(fixture.Create<int>() % 365 + 1), CreateNonMidnightTimeOfDaySpecimen(fixture));

  internal static TimeSpan CreateNonMidnightTimeOfDaySpecimen(Fixture fixture)
  {
    var seconds = Math.Abs(fixture.Create<int>()) % (int)TimeSpan.FromDays(1).TotalSeconds;
    if (seconds == 0)
      seconds = 1;
    return TimeSpan.FromSeconds(seconds);
  }

  private static string CreateRandomString(Fixture fixture, string alphabet, int length) =>
    new string(Enumerable.Range(0, length)
      .Select(_ => alphabet[Math.Abs(fixture.Create<int>()) % alphabet.Length])
      .ToArray());
}

/// <summary>Fluent builder for Spotify catalogue input specimens — release is always date-only.</summary>
public sealed class SpotifyCatalogueInputBuilder
{
  private readonly Fixture _fixture;
  private string? _spotifyId;
  private string? _title;
  private string? _description;
  private TimeSpan? _duration;
  private DateTime? _release;
  private Uri? _spotifyUrl;
  private Uri? _image;

  internal SpotifyCatalogueInputBuilder(Fixture fixture) => _fixture = fixture;

  public SpotifyCatalogueInputBuilder WithSpotifyId(string spotifyId)
  {
    _spotifyId = spotifyId;
    return this;
  }

  public SpotifyCatalogueInputBuilder WithTitle(string title)
  {
    _title = title;
    return this;
  }

  public SpotifyCatalogueInputBuilder WithDescription(string description)
  {
    _description = description;
    return this;
  }

  public SpotifyCatalogueInputBuilder WithDuration(TimeSpan duration)
  {
    _duration = duration;
    return this;
  }

  public SpotifyCatalogueInputBuilder WithRelease(DateTime release)
  {
    _release = release.Date;
    return this;
  }

  public SpotifyCatalogueInputBuilder WithSpotifyUrl(Uri spotifyUrl)
  {
    _spotifyUrl = spotifyUrl;
    return this;
  }

  public SpotifyCatalogueInputBuilder WithImage(Uri? image)
  {
    _image = image;
    return this;
  }

  public SpotifyCatalogueInput Create()
  {
    var id = _spotifyId ?? DomainTestFixture.CreateSpotifyIdSpecimen(_fixture);
    return new SpotifyCatalogueInput(
      id,
      _title ?? DomainTestFixture.CreateTitleSpecimen(_fixture),
      _description ?? _fixture.Create<string>(),
      _duration ?? DomainTestFixture.CreateDurationSpecimen(_fixture),
      (_release ?? DomainTestFixture.CreateSpotifyReleaseSpecimen(_fixture)).Date,
      _spotifyUrl ?? new Uri($"https://open.spotify.com/episode/{id}"),
      _image);
  }
}

/// <summary>Fluent builder for Apple catalogue input specimens.</summary>
public sealed class AppleCatalogueInputBuilder
{
  private readonly Fixture _fixture;
  private long? _appleId;
  private string? _title;
  private string? _description;
  private TimeSpan? _duration;
  private DateTime? _release;
  private Uri? _appleUrl;
  private Uri? _image;

  internal AppleCatalogueInputBuilder(Fixture fixture) => _fixture = fixture;

  public AppleCatalogueInputBuilder WithAppleId(long appleId)
  {
    _appleId = appleId;
    return this;
  }

  public AppleCatalogueInputBuilder WithTitle(string title)
  {
    _title = title;
    return this;
  }

  public AppleCatalogueInputBuilder WithDescription(string description)
  {
    _description = description;
    return this;
  }

  public AppleCatalogueInputBuilder WithDuration(TimeSpan duration)
  {
    _duration = duration;
    return this;
  }

  public AppleCatalogueInputBuilder WithRelease(DateTime release)
  {
    _release = release;
    return this;
  }

  public AppleCatalogueInputBuilder WithAppleUrl(Uri appleUrl)
  {
    _appleUrl = appleUrl;
    return this;
  }

  public AppleCatalogueInputBuilder WithImage(Uri? image)
  {
    _image = image;
    return this;
  }

  public AppleCatalogueInput Create()
  {
    var id = _appleId ?? DomainTestFixture.CreateAppleIdSpecimen(_fixture);
    return new AppleCatalogueInput(
      id,
      _title ?? DomainTestFixture.CreateTitleSpecimen(_fixture),
      _description ?? _fixture.Create<string>(),
      _duration ?? DomainTestFixture.CreateDurationSpecimen(_fixture),
      _release ?? DomainTestFixture.CreateAppleReleaseSpecimen(_fixture),
      _appleUrl ?? new Uri($"https://podcasts.apple.com/us/podcast/episode/id{id}"),
      _image);
  }
}

/// <summary>Fluent builder for YouTube catalogue input specimens.</summary>
public sealed class YouTubeCatalogueInputBuilder
{
  private readonly Fixture _fixture;
  private string? _youTubeId;
  private string? _title;
  private string? _description;
  private TimeSpan? _duration;
  private DateTime? _release;
  private Uri? _youTubeUrl;
  private Uri? _image;

  internal YouTubeCatalogueInputBuilder(Fixture fixture) => _fixture = fixture;

  public YouTubeCatalogueInputBuilder WithYouTubeId(string youTubeId)
  {
    _youTubeId = youTubeId;
    return this;
  }

  public YouTubeCatalogueInputBuilder WithTitle(string title)
  {
    _title = title;
    return this;
  }

  public YouTubeCatalogueInputBuilder WithDescription(string description)
  {
    _description = description;
    return this;
  }

  public YouTubeCatalogueInputBuilder WithDuration(TimeSpan duration)
  {
    _duration = duration;
    return this;
  }

  public YouTubeCatalogueInputBuilder WithRelease(DateTime release)
  {
    _release = release;
    return this;
  }

  public YouTubeCatalogueInputBuilder WithYouTubeUrl(Uri youTubeUrl)
  {
    _youTubeUrl = youTubeUrl;
    return this;
  }

  public YouTubeCatalogueInputBuilder WithImage(Uri? image)
  {
    _image = image;
    return this;
  }

  public YouTubeCatalogueInput Create()
  {
    var id = _youTubeId ?? DomainTestFixture.CreateYouTubeIdSpecimen(_fixture);
    return new YouTubeCatalogueInput(
      id,
      _title ?? DomainTestFixture.CreateTitleSpecimen(_fixture),
      _description ?? _fixture.Create<string>(),
      _duration ?? DomainTestFixture.CreateDurationSpecimen(_fixture),
      _release ?? DomainTestFixture.CreateYouTubeReleaseSpecimen(_fixture),
      _youTubeUrl ?? new Uri($"https://www.youtube.com/watch?v={id}"),
      _image);
  }
}

/// <summary>Fluent builder for ResolvedSpotifyItem input specimens — release is always date-only.</summary>
public sealed class ResolvedSpotifyItemInputBuilder
{
  private readonly Fixture _fixture;
  private string? _episodeId;
  private string? _title;
  private string? _description;
  private DateTime? _release;
  private TimeSpan? _duration;
  private Uri? _url;
  private Uri? _image;

  internal ResolvedSpotifyItemInputBuilder(Fixture fixture) => _fixture = fixture;

  public ResolvedSpotifyItemInputBuilder WithEpisodeId(string episodeId)
  {
    _episodeId = episodeId;
    return this;
  }

  public ResolvedSpotifyItemInputBuilder WithTitle(string title)
  {
    _title = title;
    return this;
  }

  public ResolvedSpotifyItemInputBuilder WithDescription(string description)
  {
    _description = description;
    return this;
  }

  public ResolvedSpotifyItemInputBuilder WithRelease(DateTime release)
  {
    _release = release.Date;
    return this;
  }

  public ResolvedSpotifyItemInputBuilder WithDuration(TimeSpan duration)
  {
    _duration = duration;
    return this;
  }

  public ResolvedSpotifyItemInputBuilder WithUrl(Uri? url)
  {
    _url = url;
    return this;
  }

  public ResolvedSpotifyItemInputBuilder WithImage(Uri? image)
  {
    _image = image;
    return this;
  }

  public ResolvedSpotifyItemInput Create()
  {
    var id = _episodeId ?? DomainTestFixture.CreateSpotifyIdSpecimen(_fixture);
    return new ResolvedSpotifyItemInput(
      id,
      _title ?? DomainTestFixture.CreateTitleSpecimen(_fixture),
      _description ?? _fixture.Create<string>(),
      (_release ?? DomainTestFixture.CreateSpotifyReleaseSpecimen(_fixture)).Date,
      _duration ?? DomainTestFixture.CreateDurationSpecimen(_fixture),
      _url ?? new Uri($"https://open.spotify.com/episode/{id}"),
      _image);
  }
}

/// <summary>Fluent builder for ResolvedAppleItem input specimens.</summary>
public sealed class ResolvedAppleItemInputBuilder
{
  private readonly Fixture _fixture;
  private long? _episodeId;
  private bool _omitEpisodeId;
  private string? _title;
  private string? _description;
  private DateTime? _release;
  private TimeSpan? _duration;
  private Uri? _url;
  private Uri? _image;

  internal ResolvedAppleItemInputBuilder(Fixture fixture) => _fixture = fixture;

  public ResolvedAppleItemInputBuilder WithEpisodeId(long episodeId)
  {
    _episodeId = episodeId;
    _omitEpisodeId = false;
    return this;
  }

  public ResolvedAppleItemInputBuilder WithoutEpisodeId()
  {
    _omitEpisodeId = true;
    _episodeId = null;
    return this;
  }

  public ResolvedAppleItemInputBuilder WithTitle(string title)
  {
    _title = title;
    return this;
  }

  public ResolvedAppleItemInputBuilder WithDescription(string description)
  {
    _description = description;
    return this;
  }

  public ResolvedAppleItemInputBuilder WithRelease(DateTime release)
  {
    _release = release;
    return this;
  }

  public ResolvedAppleItemInputBuilder WithDuration(TimeSpan duration)
  {
    _duration = duration;
    return this;
  }

  public ResolvedAppleItemInputBuilder WithUrl(Uri? url)
  {
    _url = url;
    return this;
  }

  public ResolvedAppleItemInputBuilder WithImage(Uri? image)
  {
    _image = image;
    return this;
  }

  public ResolvedAppleItemInput Create()
  {
    long? id = _omitEpisodeId
      ? null
      : _episodeId ?? DomainTestFixture.CreateAppleIdSpecimen(_fixture);
    return new ResolvedAppleItemInput(
      id,
      _title ?? DomainTestFixture.CreateTitleSpecimen(_fixture),
      _description ?? _fixture.Create<string>(),
      _release ?? DomainTestFixture.CreateAppleReleaseSpecimen(_fixture),
      _duration ?? DomainTestFixture.CreateDurationSpecimen(_fixture),
      _url ?? new Uri($"https://podcasts.apple.com/us/podcast/episode/id{id}"),
      _image ?? new Uri($"https://example.com/apple-art-{id}.jpg"));
  }
}

/// <summary>Fluent builder for ResolvedYouTubeItem input specimens.</summary>
public sealed class ResolvedYouTubeItemInputBuilder
{
  private readonly Fixture _fixture;
  private string? _episodeId;
  private string? _title;
  private string? _description;
  private DateTime? _release;
  private TimeSpan? _duration;
  private Uri? _url;
  private Uri? _image;

  internal ResolvedYouTubeItemInputBuilder(Fixture fixture) => _fixture = fixture;

  public ResolvedYouTubeItemInputBuilder WithEpisodeId(string episodeId)
  {
    _episodeId = episodeId;
    return this;
  }

  public ResolvedYouTubeItemInputBuilder WithTitle(string title)
  {
    _title = title;
    return this;
  }

  public ResolvedYouTubeItemInputBuilder WithDescription(string description)
  {
    _description = description;
    return this;
  }

  public ResolvedYouTubeItemInputBuilder WithRelease(DateTime release)
  {
    _release = release;
    return this;
  }

  public ResolvedYouTubeItemInputBuilder WithDuration(TimeSpan duration)
  {
    _duration = duration;
    return this;
  }

  public ResolvedYouTubeItemInputBuilder WithUrl(Uri? url)
  {
    _url = url;
    return this;
  }

  public ResolvedYouTubeItemInputBuilder WithImage(Uri? image)
  {
    _image = image;
    return this;
  }

  public ResolvedYouTubeItemInput Create()
  {
    var id = _episodeId ?? DomainTestFixture.CreateYouTubeIdSpecimen(_fixture);
    return new ResolvedYouTubeItemInput(
      id,
      _title ?? DomainTestFixture.CreateTitleSpecimen(_fixture),
      _description ?? _fixture.Create<string>(),
      _release ?? DomainTestFixture.CreateYouTubeReleaseSpecimen(_fixture),
      _duration ?? DomainTestFixture.CreateDurationSpecimen(_fixture),
      _url ?? new Uri($"https://www.youtube.com/watch?v={id}"),
      _image);
  }
}

/// <summary>Fluent builder for episode specimens with platform-specific shortcuts.</summary>
public sealed class EpisodeBuilder
{
  private readonly DomainTestFixture _fixture;
  private readonly Episode _episode;

  internal EpisodeBuilder(DomainTestFixture fixture)
  {
    _fixture = fixture;
    _episode = fixture.CreateEpisode();
  }

  public EpisodeBuilder WithPodcast(Podcast podcast)
  {
    _episode.PodcastId = podcast.Id;
    return this;
  }

  public EpisodeBuilder WithId(Guid id)
  {
    _episode.Id = id;
    return this;
  }

  public EpisodeBuilder WithTitle(string title)
  {
    _episode.Title = title;
    return this;
  }

  public EpisodeBuilder WithDescription(string description)
  {
    _episode.Description = description;
    return this;
  }

  public EpisodeBuilder WithRelease(DateTime release)
  {
    _episode.ReleaseUtc = release;
    return this;
  }

  public EpisodeBuilder WithLength(TimeSpan length)
  {
    _episode.Length = length;
    return this;
  }

  public EpisodeBuilder WithSpotify(string spotifyId, Uri? url = null)
  {
    EpisodeServicePresence.SetSpotifyIdentity(_episode, spotifyId);
    if (url is not null)
      EpisodeServicePresence.Upsert(_episode, ServiceKeys.Spotify, url, null);
    return this;
  }

  public EpisodeBuilder WithYouTube(string youTubeId, Uri? url = null)
  {
    EpisodeServicePresence.SetYouTubeIdentity(_episode, youTubeId);
    if (url is not null)
      EpisodeServicePresence.Upsert(_episode, ServiceKeys.YouTube, url, null);
    return this;
  }

  public EpisodeBuilder WithApple(long appleId, Uri? url = null)
  {
    EpisodeServicePresence.SetAppleIdentity(_episode, appleId);
    if (url is not null)
      EpisodeServicePresence.Upsert(_episode, ServiceKeys.Apple, url, null);
    return this;
  }

  public EpisodeBuilder WithSpotifyImage(Uri image)
  {
    EpisodeServicePresence.SetCatalogImage(_episode, ServiceKeys.Spotify, image);
    return this;
  }

  public EpisodeBuilder WithYouTubeImage(Uri image)
  {
    EpisodeServicePresence.SetCatalogImage(_episode, ServiceKeys.YouTube, image);
    return this;
  }

  public EpisodeBuilder Customize(Action<Episode> configure)
  {
    configure(_episode);
    return this;
  }

  public Episode Create() => _episode;
}
