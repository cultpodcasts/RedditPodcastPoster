using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Amazon.S3;
using Amazon.S3.Model;
using Microsoft.Azure.Cosmos.Linq;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RedditPodcastPoster.ContentPublisher.Configuration;
using RedditPodcastPoster.ContentPublisher.Models;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.Models.HomePage;
using RedditPodcastPoster.Models.Subjects;
using RedditPodcastPoster.Persistence.Abstractions.Episodes;
using RedditPodcastPoster.Persistence.Abstractions.Providers;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.Text;
using RedditPodcastPoster.Text.Sanitisers;
using RedditPodcastPoster.PodcastServices.Abstractions.Streaming;
using RedditPodcastPoster.Models.Services;

namespace RedditPodcastPoster.ContentPublisher.Publishers;

public class HomepagePublisher(
    IPodcastRepository podcastRepository,
    IEpisodeRepository episodeRepository,
    ITextSanitiser textSanitiser,
    ISubjectsProvider subjectsProvider,
    IAmazonS3 client,
    IOptions<ContentOptions> contentOptions,
    ILookupRepository lookupRepository,
    IHomepageCataloguePlayables cataloguePlayables,
    ILogger<HomepagePublisher> logger)
    : IHomepagePublisher
{
    private static readonly JsonSerializerOptions JsonSerializerOptions = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly ContentOptions _contentOptions = contentOptions.Value;
    private readonly IReadOnlyList<Subject> _subjects = subjectsProvider.GetAll().ToBlockingEnumerable().ToList();

    public async Task<PublishHomepageResult> PublishHomepage()
    {
        var homepageContent = await GetHomePage(CancellationToken.None);
        var homepagePublished = await PublishHomepageToR2(homepageContent);
        return new PublishHomepageResult(homepagePublished);
    }

    private static bool IsRefreshWindow()
    {
        var utcNow = DateTime.UtcNow;
        return utcNow is { DayOfWeek: DayOfWeek.Monday, Hour: 0, Minute: < 20 };
    }

    private async Task<HomePageModel> GetHomePage(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        var now = DateTime.UtcNow;
        var recentCutoff = now.AddDays(-7);

        var recentPodcastsTask = podcastRepository
            .GetAllBy(
                x => (!x.Removed.IsDefined() || x.Removed == null || x.Removed == false) &&
                     (!x.Unlisted.IsDefined() || x.Unlisted == null || x.Unlisted == false) &&
                     x.LatestReleased.IsDefined() &&
                     x.LatestReleased != null &&
                     x.LatestReleased >= recentCutoff,
                x => new PodcastEntry
                {
                    Id = x.Id,
                    Name = x.Name,
                    TitleRegex = x.TitleRegex,
                    DescriptionRegex = x.DescriptionRegex,
                    KnownTerms = x.KnownTerms
                })
            .ToListAsync(ct)
            .AsTask();

        var recentEpisodesTask = GetRecentEpisodes(recentPodcastsTask, recentCutoff, now, ct);
        var recentCatalogueTask = cataloguePlayables.GetRecent(recentCutoff, now, ct);

        var homePageCache = await ResolveHomePageCache(Task.WhenAll(recentEpisodesTask, recentCatalogueTask), ct);
        var activeEpisodeCount = homePageCache.ActiveEpisodeCount ?? 0;

        var recentCatalogue = recentCatalogueTask.Result;
        // While a catalogue migration unit is mid-flight (or stopped after writing its destination), the same
        // playable GUID can be in Episodes and in its new container. Keep the catalogue row only.
        var catalogueIds = recentCatalogue.Select(x => x.Id).ToHashSet();
        var recentEpisodes = recentEpisodesTask.Result
            .Where(x => !catalogueIds.Contains(x.EpisodeId) && IncludeInHomepageWindow(x.Release, now))
            .ToList();
        var podcasts = recentPodcastsTask.Result.ToDictionary(x => x.Id);

        var orderedPodcasts = recentEpisodes
            .Select(episode =>
            {
                podcasts.TryGetValue(episode.PodcastId, out var podcast);
                return new PodcastResult
                {
                    ParentId = episode.PodcastId,
                    PodcastName = episode.PodcastName ?? podcast?.Name ?? string.Empty,
                    TitleRegex = podcast?.TitleRegex ?? string.Empty,
                    DescriptionRegex = podcast?.DescriptionRegex ?? string.Empty,
                    EpisodeId = episode.EpisodeId,
                    EpisodeTitle = episode.EpisodeTitle,
                    EpisodeDescription = episode.EpisodeDescription,
                    Release = episode.Release,
                    Ids = episode.Ids,
                    Services = episode.Services,
                    Length = episode.Length,
                    Subjects = episode.Subjects.Count > 0 ? episode.Subjects.ToArray() : null,
                    Images = episode.Images,
                    ImageRemoved = episode.ImageRemoved,
                    KnownTerms = podcast?.KnownTerms,
                    Language = episode.Language
                };
            })
            .Concat(recentCatalogue.Select(ToPodcastResult))
            .OrderByDescending(x => x.Release)
            .ToList();

        var sanitizedPodcasts = await Task.WhenAll(orderedPodcasts.Select(Sanitise));

        return new HomePageModel
        {
            EpisodeCount = activeEpisodeCount,
            RecentEpisodes = sanitizedPodcasts.Select(ToRecentEpisode),
            TotalDuration = homePageCache.TotalDuration
        };
    }

    /// <summary>
    /// News reports, TV show episodes and films share the podcast pipeline: the parent (news organisation or
    /// TV show) stands in for the podcast, so its name fills <c>podcastName</c> and its title/description
    /// regexes and known terms sanitise the item. A film has no parent, so its own name is used and it has no regexes.
    /// </summary>
    internal static PodcastResult ToPodcastResult(HomepageCataloguePlayable item) => new()
    {
        ContentKind = item.ContentKind,
        PodcastName = item.ParentName,
        TitleRegex = item.TitleRegex,
        DescriptionRegex = item.DescriptionRegex,
        EpisodeId = item.Id,
        EpisodeTitle = item.Title,
        EpisodeDescription = item.Description,
        Release = item.Release,
        Ids = item.Ids,
        Services = item.Services,
        Length = item.Length,
        Subjects = item.Subjects.Count > 0 ? item.Subjects.ToArray() : null,
        Images = item.Images,
        KnownTerms = item.KnownTerms,
        Language = item.Language,
        ParentId = item.ParentId ?? Guid.Empty
    };

    /// <summary>
    /// An item belongs on the homepage once <paramref name="now"/> is on or after its release instant.
    /// Future-dated items are hidden until that moment so they cannot create a day group of their own.
    /// </summary>
    internal static bool IncludeInHomepageWindow(DateTime release, DateTime now) =>
        release <= now;

    private async Task<List<RecentEpisodeEntry>> GetRecentEpisodes(
        Task<List<PodcastEntry>> recentPodcastsTask,
        DateTime recentCutoff,
        DateTime until,
        CancellationToken ct)
    {
        var podcasts = await recentPodcastsTask;
        var episodeLists = await Task.WhenAll(podcasts.Select(podcast => LoadRecentEpisodes(podcast, recentCutoff, until, ct)));
        return episodeLists.SelectMany(x => x).ToList();
    }

    private async Task<List<RecentEpisodeEntry>> LoadRecentEpisodes(
        PodcastEntry podcast,
        DateTime recentCutoff,
        DateTime until,
        CancellationToken ct)
    {
        var recentEpisodes = new List<RecentEpisodeEntry>();

        await foreach (var episode in episodeRepository.GetByPodcastId(
                           podcast.Id,
                           EpisodeCosmosFilters.And(
                               EpisodeCosmosFilters.And(
                                   EpisodeCosmosFilters.ReleasedOnOrAfter(recentCutoff),
                                   x => x.ReleaseSort <= until),
                               x => !x.Ignored && !x.Removed)))
        {
            ct.ThrowIfCancellationRequested();
            if (!IncludeInHomepageWindow(episode.ReleaseUtc, until))
            {
                continue;
            }

            EpisodeServicePresence.NormalizeCatalog(episode);

            recentEpisodes.Add(new RecentEpisodeEntry
            {
                PodcastId = episode.PodcastId,
                PodcastName = episode.PodcastName,
                EpisodeId = episode.Id,
                EpisodeTitle = episode.Title,
                EpisodeDescription = episode.Description,
                Release = episode.ReleaseUtc,
                Services = episode.Services,
                Ids = episode.Ids,
                Length = episode.Length,
                Subjects = episode.Subjects,
                Images = EpisodeServicePresence.ToEpisodeImages(episode),
                ImageRemoved = episode.IsImageRemoved(),
                Language = episode.Language
            });
        }

        return recentEpisodes;
    }

    private async Task<HomePageCache> ResolveHomePageCache(Task recentEpisodesTask, CancellationToken ct)
    {
        var homePageCache = await lookupRepository.GetHomePageCache() ?? new HomePageCache();
        var isRefreshWindow = IsRefreshWindow();
        var shouldRefreshDuration = isRefreshWindow || homePageCache.TotalDuration == default;
        var shouldRefreshCount = isRefreshWindow || homePageCache.ActiveEpisodeCount == null;

        Task<List<TimeSpan>>? durationEpisodesTask = null;
        Task<List<Guid>>? countEpisodesTask = null;
        Task<IReadOnlyList<TimeSpan>>? durationCatalogueTask = null;
        Task<int>? countCatalogueTask = null;

        if (shouldRefreshDuration)
        {
            durationEpisodesTask = episodeRepository
                .GetAllBy(
                    EpisodeCosmosFilters.And(
                        EpisodeCosmosFilters.And(
                            EpisodeCosmosFilters.ParentNotRemoved,
                            EpisodeCosmosFilters.ParentNotUnlisted),
                        x => !x.Removed && !x.Ignored),
                    x => x.Length)
                .ToListAsync(ct)
                .AsTask();
            durationCatalogueTask = cataloguePlayables.GetActiveDurations(ct);
        }

        if (shouldRefreshCount)
        {
            countEpisodesTask = episodeRepository
                .GetAllBy(
                    EpisodeCosmosFilters.And(
                        EpisodeCosmosFilters.And(
                            EpisodeCosmosFilters.ParentNotRemoved,
                            EpisodeCosmosFilters.ParentNotUnlisted),
                        x => !x.Removed),
                    x => x.Id)
                .ToListAsync(ct)
                .AsTask();
            countCatalogueTask = cataloguePlayables.CountActive(ct);
        }

        await Task.WhenAll(
            [
                recentEpisodesTask,
                durationEpisodesTask ?? Task.CompletedTask,
                countEpisodesTask ?? Task.CompletedTask,
                durationCatalogueTask ?? Task.CompletedTask,
                countCatalogueTask ?? Task.CompletedTask
            ]);

        // Episode count and total duration cover every playable kind: podcast episodes plus news reports,
        // TV show episodes and films (which the catalogue migration moves out of the Episodes container).
        if (durationEpisodesTask != null)
        {
            homePageCache.TotalDuration = TimeSpan.FromTicks(
                durationEpisodesTask.Result.Sum(x => x.Ticks) +
                (durationCatalogueTask?.Result.Sum(x => x.Ticks) ?? 0));
        }

        if (countEpisodesTask != null)
        {
            homePageCache.ActiveEpisodeCount = countEpisodesTask.Result.Count + (countCatalogueTask?.Result ?? 0);
        }

        if (durationEpisodesTask != null || countEpisodesTask != null)
        {
            await lookupRepository.SaveHomePageCache(homePageCache);
        }

        return homePageCache;
    }

    internal static RecentEpisode ToRecentEpisode(PodcastResult x)
    {
        return new RecentEpisode
        {
            EpisodeId = x.EpisodeId,
            EpisodeDescription = WebUtility.HtmlDecode(x.EpisodeDescription),
            EpisodeTitle = WebUtility.HtmlDecode(x.EpisodeTitle),
            PodcastName = x.PodcastName,
            ContentKind = x.ContentKind,
            Release = x.Release,
            Ids = x.Ids,
            Services = x.Services,
            Length = TimeSpan.FromSeconds(Math.Round(x.Length.TotalSeconds)),
            Subjects = x.Subjects != null && x.Subjects.Any() ? x.Subjects : null,
            // #1500: a curator-removed image publishes no image plus imageRemoved, so the site shows no art
            // instead of synthesizing the YouTube thumbnail.
            Image = x.ImageRemoved
                ? null
                : EpisodeServicePresence.CoalescedImage(x.Services, StreamingServiceCatalog.ImageCoalesceOrder),
            ImageRemoved = x.ImageRemoved ? true : null,
            Language = NormaliseHomepageLanguage(x.Language)
        };
    }

    /// <summary>
    /// Omit English (and empty) so the homepage payload only carries non-English tags.
    /// </summary>
    private static string? NormaliseHomepageLanguage(string? language)
    {
        if (string.IsNullOrWhiteSpace(language))
        {
            return null;
        }

        var trimmed = language.Trim();
        if (trimmed.StartsWith("en", StringComparison.OrdinalIgnoreCase) &&
            (trimmed.Length == 2 || trimmed[2] is '-' or '_'))
        {
            return null;
        }

        return trimmed;
    }

    private async Task<PodcastResult> Sanitise(PodcastResult podcastResult)
    {
        var rawEpisodeTitle = podcastResult.EpisodeTitle;
        // Case-insensitive like every other title-regex site (Podcast.TitleFlags), so a news organisation's
        // "\| 7NEWS" suffix pattern still strips "| 7News" (#1378).
        var titleRegex = Podcast.CreateTitleRegex(podcastResult.TitleRegex);

        var subjectKnownTerms = (podcastResult.Subjects ?? [])
            .Select(x => _subjects.SingleOrDefault(y => y.Name == x))
            .SelectMany(x => x?.KnownTerms ?? [])
            .ToArray();

        podcastResult.EpisodeTitle = await textSanitiser.SanitiseTitle(
            podcastResult.EpisodeTitle,
            titleRegex,
            podcastResult.KnownTerms ?? [],
            subjectKnownTerms,
            podcastResult.Language,
            podcastResult.ParentId == Guid.Empty ? null : podcastResult.ParentId);

        podcastResult.EpisodeDescription = SanitiseDescription(podcastResult, rawEpisodeTitle, textSanitiser);
        return podcastResult;
    }

    /// <summary>
    /// Sanitises a homepage episode's description. The description regex tokens
    /// (<c>{episode-title}</c>, <c>{podcast-name}</c>) are resolved from <paramref name="rawEpisodeTitle" />, the title
    /// captured before <see cref="ITextSanitiser.SanitiseTitle(string, Regex?, string[], string[], string?, Guid?)" />
    /// rewrites it, because the raw title is what the feed description starts with.
    /// </summary>
    internal static string SanitiseDescription(
        PodcastResult podcastResult,
        string rawEpisodeTitle,
        ITextSanitiser textSanitiser)
    {
        var descRegex = DescriptionRegexTokens.Create(
            podcastResult.DescriptionRegex,
            rawEpisodeTitle,
            podcastResult.PodcastName);

        return textSanitiser.SanitiseDescription(podcastResult.EpisodeDescription, descRegex);
    }

    private async Task<bool> PublishHomepageToR2(HomePageModel homepageContent)
    {
        var request = new PutObjectRequest
        {
            BucketName = _contentOptions.BucketName,
            Key = _contentOptions.HomepageKey,
            ContentBody = JsonSerializer.Serialize(homepageContent, JsonSerializerOptions),
            ContentType = "application/json",
            DisablePayloadSigning = true
        };

        try
        {
            await client.PutObjectAsync(request);
            logger.LogInformation("Completed '{MethodName}'.", nameof(PublishHomepage));
            return true;
        }
        catch (Exception ex)
        {
            logger.LogError(ex,
                "{MethodName} - Failed to upload homepage-content to R2. BucketName: '{BucketName}', Key: '{Key}'.",
                nameof(PublishHomepage), _contentOptions.BucketName, _contentOptions.HomepageKey);
            return false;
        }
    }

    private sealed record PodcastEntry
    {
        public Guid Id { get; init; }
        public string Name { get; init; } = string.Empty;
        public string TitleRegex { get; init; } = string.Empty;
        public string DescriptionRegex { get; init; } = string.Empty;
        public string[]? KnownTerms { get; init; }
    }

    private sealed record RecentEpisodeEntry
    {
        public Guid PodcastId { get; init; }
        public string? PodcastName { get; init; }
        public Guid EpisodeId { get; init; }
        public string EpisodeTitle { get; init; } = string.Empty;
        public string EpisodeDescription { get; init; } = string.Empty;
        public DateTime Release { get; init; }
        public Dictionary<string, ServiceLink>? Services { get; init; }
        public EpisodeIds? Ids { get; init; }
        public TimeSpan Length { get; init; }
        public List<string> Subjects { get; init; } = [];
        public EpisodeImages? Images { get; init; }
        public bool ImageRemoved { get; init; }
        public string? Language { get; init; }
    }
}
