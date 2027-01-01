using Microsoft.Azure.Cosmos.Linq;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RedditPodcastPoster.Configuration.Extensions;
using RedditPodcastPoster.Configuration.Options;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Models.ContentKinds;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.News;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.Models.TvShows;
using RedditPodcastPoster.Persistence.Abstractions.Episodes;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.Persistence.Abstractions.Auditing;

namespace RedditPodcastPoster.SocialPosting.Episodes;

public class CataloguePlayableSocialPosts(
    ITvShowRepository tvShowRepository,
    ITvShowEpisodeRepository tvShowEpisodeRepository,
    INewsOrganisationRepository newsOrganisationRepository,
    INewsShowRepository newsShowRepository,
    INewsReportRepository newsReportRepository,
    IFilmRepository filmRepository,
    IPodcastEpisodeFilter podcastEpisodeFilter,
    IOptions<PostingCriteria> postingCriteria,
    ILogger<CataloguePlayableSocialPosts> logger)
    : ICataloguePlayableSocialPosts
{
    private readonly PostingCriteria _postingCriteria = postingCriteria.Value;

    public async Task<IReadOnlyList<PodcastEpisode>> GetUntweeted()
    {
        var candidates = await GetCandidates(DateTimeExtensions.DaysAgo(_postingCriteria.TweetDays));
        return await FilterReady(
            candidates,
            _postingCriteria.TweetDays,
            podcastEpisodeFilter.GetMostRecentUntweetedCataloguePlayables);
    }

    public async Task<IReadOnlyList<PodcastEpisode>> GetBlueskyReady()
    {
        var candidates = await GetCandidates(DateTimeExtensions.DaysAgo(_postingCriteria.BlueSkyDays));
        return await FilterReady(
            candidates,
            _postingCriteria.BlueSkyDays,
            podcastEpisodeFilter.GetMostRecentBlueskyReadyCataloguePlayables);
    }

    public Task MarkTweeted(PodcastEpisode item, string? tweetPost) =>
        Update(item, playable => SetTweeted(playable, tweetPost), film => SetTweeted(film, tweetPost));

    public Task MarkNotTweetable(PodcastEpisode item, string reason) =>
        Update(item, playable => SetNotTweetable(playable, reason), film => SetNotTweetable(film, reason));

    private static void SetTweeted(IPromotable stored, string? tweetPost)
    {
        if (!string.IsNullOrWhiteSpace(tweetPost))
        {
            stored.TweetPost = tweetPost;
            return;
        }

        stored.OldTweeted = true;
    }

    private static void SetNotTweetable(IPromotable stored, string reason) =>
        PromotableTweetSkip.ApplyNotTweetable(stored, reason);

    public Task MarkBlueskyPosted(PodcastEpisode item, string blueskyPostUri) =>
        Update(item, playable => playable.BlueskyPost = blueskyPostUri, film => film.BlueskyPost = blueskyPostUri);

    public Task ClearIgnoredAndRemoved(PodcastEpisode item) =>
        Update(
            item,
            playable =>
            {
                playable.Ignored = false;
                playable.Removed = false;
            },
            film =>
            {
                film.Ignored = false;
                film.Removed = false;
            });

    private async Task<IReadOnlyList<PodcastEpisode>> GetCandidates(DateTime since)
    {
        var items = new List<PodcastEpisode>();

        var tvShows = await tvShowRepository
            .GetAllBy(x => (!x.Removed.IsDefined() || x.Removed == null || x.Removed == false) &&
                           x.LatestReleased.IsDefined() && x.LatestReleased != null &&
                           x.LatestReleased >= since)
            .ToArrayAsync();
        foreach (var tvShow in tvShows)
        {
            var episodes = await tvShowEpisodeRepository
                .GetByTvShowId(tvShow.Id, PlayableCosmosFilters.ReleasedOnOrAfter<TvShowEpisode>(since))
                .ToArrayAsync();
            items.AddRange(episodes.Select(e => CatalogueParentKindMapper.ToPostProjection(e, tvShow)));
        }

        var (organisations, shows) = await AddNewsCandidates(items, since);

        // A film has no releaseCosmosFallback: a document written before releaseSort existed only has
        // release, and its ReleaseSort is rebuilt from that on read. Fetch those too and let the
        // podcast filter's ReleaseUtc window apply.
        var films = await filmRepository
            .GetAllBy(x => (!x.Removed.IsDefined() || x.Removed == null || x.Removed == false) &&
                           (!x.ReleaseSort.IsDefined() || x.ReleaseSort >= since))
            .ToArrayAsync();
        items.AddRange(films.Select(CatalogueParentKindMapper.ToPostProjection));

        logger.LogInformation(
            "Catalogue social-post candidates since '{Since:O}': tv-shows {TvShows}, news-organisations {Organisations}, news-shows {NewsShows}, films {Films}, items {Items}.",
            since, tvShows.Length, organisations, shows, films.Length, items.Count);
        return items;
    }

    /// <summary>
    /// News candidates (#1616 slice 4). A report under a <see cref="NewsShow"/> is posted as the show's (flat
    /// <c>/news/{outlet}/{show}/{shortId}</c> since #1652, the show's handles, hashtags, title regex and removed state); a desk
    /// report is posted as the organisation's. Every report is stored in its organisation's partition, so each
    /// organisation is read once. An organisation is read when it, or one of its shows, was released since the
    /// cut-off: <c>IndexNewsShow</c> raises the show's <c>LatestReleased</c> and the organisation's can lag behind it.
    /// A removed organisation or show contributes nothing.
    /// </summary>
    private async Task<(int Organisations, int Shows)> AddNewsCandidates(List<PodcastEpisode> items, DateTime since)
    {
        var recentOrganisations = await newsOrganisationRepository
            .GetAllBy(x => (!x.Removed.IsDefined() || x.Removed == null || x.Removed == false) &&
                           x.LatestReleased.IsDefined() && x.LatestReleased != null &&
                           x.LatestReleased >= since)
            .ToArrayAsync();
        var recentShows = await newsShowRepository
            .GetAllBy(x => (!x.Removed.IsDefined() || x.Removed == null || x.Removed == false) &&
                           x.LatestReleased.IsDefined() && x.LatestReleased != null &&
                           x.LatestReleased >= since)
            .ToArrayAsync();

        var organisations = recentOrganisations.ToDictionary(x => x.Id);
        foreach (var organisationId in recentShows.Select(x => x.NewsOrganisationId).Distinct()
                     .Where(id => !organisations.ContainsKey(id)))
        {
            var organisation = await newsOrganisationRepository.GetNewsOrganisation(organisationId);
            if (organisation is not null && !organisation.IsRemoved())
            {
                organisations[organisationId] = organisation;
            }
        }

        var shows = recentShows.ToDictionary(x => x.Id);
        foreach (var organisation in organisations.Values)
        {
            var reports = await newsReportRepository
                .GetByNewsOrganisationId(
                    organisation.Id,
                    PlayableCosmosFilters.ReleasedOnOrAfter<NewsReport>(since))
                .ToArrayAsync();
            foreach (var report in reports)
            {
                if (report.NewsShowId is not { } showId)
                {
                    items.Add(CatalogueParentKindMapper.ToPostProjection(report, organisation));
                    continue;
                }

                if (!shows.TryGetValue(showId, out var show))
                {
                    // Same fallback as CataloguePlayableResolver: the report's denormalised show when the row is gone.
                    show = await newsShowRepository.GetNewsShow(showId)
                           ?? new NewsShow(report.NewsShowName?.Trim() ?? string.Empty)
                           {
                               Id = showId,
                               NewsOrganisationId = report.NewsOrganisationId,
                               Removed = report.ParentRemoved
                           };
                    shows[showId] = show;
                }

                if (!show.IsRemoved())
                {
                    items.Add(CatalogueParentKindMapper.ToPostProjection(report, show, organisation.Name));
                }
            }
        }

        return (organisations.Count, recentShows.Length);
    }

    /// <summary>
    /// Applies the podcast readiness rules (holds, window, YouTube delay) via the catalogue methods of <see cref="IPodcastEpisodeFilter"/>, which accept any watch/listen URL (#1674), then restores
    /// <see cref="PodcastEpisode.ContentKind"/> (the filter rewraps pairs without it).
    /// </summary>
    private async Task<IReadOnlyList<PodcastEpisode>> FilterReady(
        IReadOnlyList<PodcastEpisode> candidates,
        int numberOfDays,
        Func<PodcastBase, IEnumerable<Episode>, int, Task<IEnumerable<PodcastEpisode>>> filter)
    {
        if (candidates.Count == 0)
        {
            return [];
        }

        var candidateByEpisodeId = candidates.ToDictionary(x => x.Episode.Id);
        var ready = new List<PodcastEpisode>();
        foreach (var group in candidates.GroupBy(x => x.Podcast.Id))
        {
            var podcast = group.First().Podcast;
            var filtered = await filter(podcast, group.Select(x => x.Episode), numberOfDays);
            foreach (var item in filtered)
            {
                if (!candidateByEpisodeId.TryGetValue(item.Episode.Id, out var candidate))
                {
                    throw new InvalidOperationException(
                        $"Catalogue filter returned episode '{item.Episode.Id}' with no ContentKind among the candidates; Update requires ContentKind.");
                }

                // The filter rewraps pairs: restore the kind and the nested-link outlet of a show report (#1652).
                ready.Add(item with
                {
                    ContentKind = candidate.ContentKind,
                    NewsOrganisationName = candidate.NewsOrganisationName
                });
            }
        }

        var ordered = ready.OrderByDescending(x => x.Episode.ReleaseUtc).ToArray();
        logger.LogInformation(
            "Catalogue social-post filter: candidates {Candidates}, ready {Ready}, skipped {Skipped}.",
            candidates.Count, ordered.Length, candidates.Count - ordered.Length);
        return ordered;
    }

    private async Task Update(PodcastEpisode item, Action<Playable> setPlayable, Action<Models.Films.Film> setFilm)
    {
        using var actor = AuditActorAccessor.Refine(
            AuditTaskNames.SocialPostCatalogue, AuditTaskNames.SocialPostTweet, AuditTaskNames.SocialPostBluesky);
        ArgumentNullException.ThrowIfNull(item);
        switch (item.ContentKind)
        {
            case nameof(ContentKind.TvShowEpisode):
            {
                var stored = await tvShowEpisodeRepository.GetTvShowEpisode(item.Podcast.Id, item.Episode.Id)
                             ?? throw NotFound(item);
                setPlayable(stored);
                await tvShowEpisodeRepository.Save(stored);
                break;
            }
            case nameof(ContentKind.NewsReport):
            {
                var stored = await FindNewsReport(item) ?? throw NotFound(item);
                setPlayable(stored);
                await newsReportRepository.Save(stored);
                break;
            }
            case nameof(ContentKind.Film):
            {
                // Re-read on 412. The flag is applied to the film that is saved, so a trailer attached since the
                // post was composed is still on that film. The episode row for that trailer is already deleted.
                if (await filmRepository.Update(item.Episode.Id, stored =>
                    {
                        setFilm(stored);
                        return true;
                    }) is null)
                {
                    throw NotFound(item);
                }

                break;
            }
            default:
                throw new ArgumentException(
                    $"'{item.ContentKind}' is not a catalogue playable kind; podcast episodes are saved through the episode repository.",
                    nameof(item));
        }
    }

    /// <summary>
    /// The stored report for a news post projection. <c>Podcast.Id</c> is the organisation id for a desk report,
    /// which is the partition key. A report under a show is projected under the show (<c>Podcast.Id</c> = show id), so
    /// the desk point read misses: resolve the show's organisation, then fall back to an id-only lookup so a report
    /// whose show row is gone still records its post (the post is already live, so a miss here would double-post).
    /// </summary>
    private async Task<NewsReport?> FindNewsReport(PodcastEpisode item)
    {
        var report = await newsReportRepository.GetNewsReport(item.Podcast.Id, item.Episode.Id);
        if (report is not null)
        {
            return report;
        }

        var show = await newsShowRepository.GetNewsShow(item.Podcast.Id);
        if (show is not null)
        {
            report = await newsReportRepository.GetNewsReport(show.NewsOrganisationId, item.Episode.Id);
            if (report is not null)
            {
                return report;
            }
        }

        return await newsReportRepository.GetBy(x => x.Id == item.Episode.Id);
    }

    private static InvalidOperationException NotFound(PodcastEpisode item) =>
        new($"{item.ContentKind} '{item.Episode.Id}' (parent '{item.Podcast.Id}') was not found when recording its social post.");
}
