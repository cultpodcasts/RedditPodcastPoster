using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using EpisodeModel = RedditPodcastPoster.Models.Episodes.Episode;
using Google.Apis.YouTube.v3.Data;
using RedditPodcastPoster.Episodes.Matching;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.PodcastServices.Abstractions;
using RedditPodcastPoster.PodcastServices.Abstractions.Extensions;
using RedditPodcastPoster.PodcastServices.Abstractions.Models;
using RedditPodcastPoster.PodcastServices.YouTube.Clients;
using RedditPodcastPoster.PodcastServices.YouTube.Extensions;
using RedditPodcastPoster.PodcastServices.YouTube.Models;
using RedditPodcastPoster.PodcastServices.YouTube.Video;
using RedditPodcastPoster.Text;
using RedditPodcastPoster.Text.Matchers;

namespace RedditPodcastPoster.PodcastServices.YouTube.Services;

public partial class YouTubeSearchResultFinder(
    IYouTubeServiceWrapper youTubeService,
    ITolerantYouTubeVideoService videoService,
    IEpisodePlatformMatcher platformMatcher,
    ILogger<YouTubeSearchResultFinder> logger)
    : IYouTubeSearchResultFinder
{
    private const int MinFuzzyScore = 70;
    private const int LegacyMinDigits = 2;
    private static readonly TimeSpan VideoDurationTolerance = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan MinDurationForPublicationDate = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan VideoDurationToleranceForPublicationDate = TimeSpan.FromMinutes(5);

    public async Task<FindEpisodeResponse?> FindMatchingYouTubeVideo(
        EpisodeModel episode,
        IList<SearchResult> searchResults,
        TimeSpan? youTubePublishDelay,
        IndexingContext indexingContext,
        Podcast? podcast = null)
    {
        var scoringPodcast = YouTubeEnrichmentCandidate.ScoringPodcast(podcast, youTubePublishDelay);
        var episodeMatchRegex = YouTubeEpisodeCandidateFilter.CreateRegex(podcast);

        // A video with a different episode number is never this episode, whichever strategy would have picked it (#1675).
        searchResults = YouTubeEpisodeCandidateFilter.ExcludeConflictingEpisodeNumbers(
            episode, podcast, searchResults, x => x.Snippet?.Title);
        if (!searchResults.Any())
        {
            return null;
        }

        var exactTitleMatch = await MatchOnExactTitleWithDuration(
            episode, searchResults, indexingContext, scoringPodcast);
        if (exactTitleMatch != null)
        {
            return exactTitleMatch;
        }

        var episodeNumberMatch = await MatchOnEpisodeNumberWithDuration(
            episode, searchResults, indexingContext, scoringPodcast, episodeMatchRegex);
        if (episodeNumberMatch != null)
        {
            return episodeNumberMatch;
        }

        var videoDetails =
            await videoService.GetVideoContentDetails(youTubeService, searchResults.Select(x => x.Id.VideoId).ToList(),
                indexingContext);


        var videoMatch = MatchOnEpisodeDuration(
            episode, searchResults, videoDetails, scoringPodcast);
        if (videoMatch != null)
        {
            return videoMatch;
        }

        SearchResult? match;
        if (episode.HasAccurateReleaseTime() && youTubePublishDelay.HasValue)
        {
            match = MatchOnPublishTimeComparedToPublishDelay(episode, searchResults, youTubePublishDelay.Value);
            if (match != null && IsPublishDelayCatalogueMatch(
                    episode, match, youTubePublishDelay.Value, videoDetails, episodeMatchRegex))
            {
                if (videoDetails != null)
                {
                    // verify duration is similar
                    var videoDetail = videoDetails.SingleOrDefault(x => x.Id == match.Id.VideoId);
                    if (videoDetail != null)
                    {
                        var matchingVideoLength = videoDetail.GetLength();
                        if (matchingVideoLength.HasValue)
                        {
                            var matchingVideoLengthDifferentTicks =
                                Math.Abs((matchingVideoLength.Value - episode.Length).Ticks);
                            if (matchingVideoLength > MinDurationForPublicationDate &&
                                matchingVideoLengthDifferentTicks < VideoDurationToleranceForPublicationDate.Ticks)
                            {
                                var candidate = YouTubeEnrichmentCandidate.ToEpisode(match, videoDetail);
                                if (YouTubeEnrichmentCandidate.MeetsStrongMatch(episode, candidate, scoringPodcast))
                                {
                                    return new FindEpisodeResponse(match, Video: videoDetail);
                                }

                                logger.LogInformation(
                                    "Rejected publish-delay match for '{episodeTitle}' because cross-platform score is below threshold.",
                                    episode.Title);
                            }
                        }
                    }
                }
            }
        }

        return await MatchOnTextClosenessWithDuration(
            episode, searchResults, indexingContext, scoringPodcast);
    }

    private FindEpisodeResponse? MatchOnEpisodeDuration(
        EpisodeModel episode,
        IList<SearchResult> searchResults,
        IList<Google.Apis.YouTube.v3.Data.Video>? videoDetails,
        Podcast scoringPodcast)
    {
        var videosWithDuration = videoDetails?
            .Where(x => YouTubeVideoDurationMatcher.HasDuration(x.GetLength()))
            .ToList();
        if (videosWithDuration != null && videosWithDuration.Any())
        {
            var matchingVideo =
                videosWithDuration.MinBy(x => Math.Abs((episode.Length - x.GetLength()!.Value).Ticks));
            var searchResult = searchResults.FirstOrDefault(x => x.Id.VideoId == matchingVideo!.Id);
            if (searchResult != null)
            {
                var matchingPair = new FindEpisodeResponse(searchResult, Video: matchingVideo);
                var video = matchingPair.Video!;
                if (IsDurationMatch(episode, video))
                {
                    var candidate = YouTubeEnrichmentCandidate.ToEpisode(searchResult, video);
                    if (!YouTubeEnrichmentCandidate.MeetsStrongMatch(episode, candidate, scoringPodcast))
                    {
                        logger.LogInformation(
                            "Rejected duration-closest match for '{episodeTitle}' because cross-platform score is below threshold.",
                            episode.Title);
                        return null;
                    }

                    logger.LogInformation(
                        "Matched episode '{episodeTitle}' and length: '{episodeLength:g}' with episode '{snippetTitle}' having length: '{matchingPairVideoLength:g}'.",
                        episode.Title, episode.Length, matchingPair.SearchResult?.Snippet.Title,
                        matchingPair.Video?.GetLength());
                    return matchingPair;
                }
            }
        }

        return null;
    }

    private bool IsDurationMatch(EpisodeModel episode, Google.Apis.YouTube.v3.Data.Video video)
    {
        var matchingVideoLength = video.GetLength() ?? TimeSpan.Zero;
        var matchingVideoLengthDifferentTicks = Math.Abs((matchingVideoLength - episode.Length).Ticks);
        var isMatch = matchingVideoLengthDifferentTicks < VideoDurationTolerance.Ticks;
        return isMatch;
    }

    private SearchResult? MatchOnTextCloseness(EpisodeModel episode,
        IList<SearchResult> searchResults)
    {
        return FuzzyMatcher.Match(episode.Title, searchResults, x => x.Snippet.Title, MinFuzzyScore);
    }

    private async Task<FindEpisodeResponse?> MatchOnEpisodeNumberWithDuration(
        EpisodeModel episode,
        IList<SearchResult> searchResults,
        IndexingContext indexingContext,
        Podcast scoringPodcast,
        Regex? episodeMatchRegex)
    {
        var match = MatchOnEpisodeNumber(episode, searchResults, episodeMatchRegex);
        if (match == null)
        {
            return null;
        }

        // The podcast's own regex says these are the same episode, so the release-date-sensitive score is not
        // asked to agree (a YouTube upload can be months after the audio). Duration still must.
        var regexSaysSame = EpisodeNumbers.Compare(episode.Title, match.Snippet?.Title, episodeMatchRegex) ==
                            EpisodeNumberVerdict.Same;
        return await ValidateSearchMatchWithDuration(
            episode, match, "episode-number", indexingContext, scoringPodcast, requireStrongScore: !regexSaysSame);
    }

    private async Task<FindEpisodeResponse?> MatchOnTextClosenessWithDuration(
        EpisodeModel episode,
        IList<SearchResult> searchResults,
        IndexingContext indexingContext,
        Podcast scoringPodcast)
    {
        var match = MatchOnTextCloseness(episode, searchResults);
        if (match == null)
        {
            return null;
        }

        return await ValidateSearchMatchWithDuration(
            episode, match, "fuzzy title", indexingContext, scoringPodcast, requireStrongScore: true);
    }

    /// <summary>
    /// The single video whose title states the same episode number as the episode: the podcast's
    /// <c>episodematch</c>, else the ep / # marker, else (legacy) the first run of at least two digits.
    /// "S4 Ep41" is 41, not 4 (#1675).
    /// </summary>
    private SearchResult? MatchOnEpisodeNumber(
        EpisodeModel episode,
        IList<SearchResult> searchResults,
        Regex? episodeMatchRegex)
    {
        var episodeNumber = EpisodeNumbers.Primary(episode.Title, episodeMatchRegex, LegacyMinDigits);
        if (episodeNumber == null)
        {
            return null;
        }

        var matchingSearchResult = searchResults
            .Where(x => EpisodeNumbers.Primary(x.Snippet?.Title, episodeMatchRegex, LegacyMinDigits) == episodeNumber)
            .ToList();

        if (matchingSearchResult.Count == 1)
        {
            return matchingSearchResult.Single();
        }

        if (matchingSearchResult.Count > 1)
        {
            logger.LogInformation(
                "Could not match on number that appears in title '{episodeNumber}' as appears in multiple episode-titles: {titles}.",
                episodeNumber, string.Join(", ", matchingSearchResult.Select(x => $"'{x.Snippet?.Title}'")));
        }

        return null;
    }

    private SearchResult? MatchOnPublishTimeComparedToPublishDelay(
        EpisodeModel episode,
        IList<SearchResult> searchResults,
        TimeSpan youTubePublishDelay)
    {
        var expectedPublish = episode.ReleaseUtc.Add(youTubePublishDelay);
        var closestEpisode = searchResults
            .Where(x => x.Snippet.PublishedAtDateTimeOffset.HasValue)
            .MinBy(x => Math.Abs(x.Snippet.PublishedAtDateTimeOffset!.Value.Subtract(expectedPublish).Ticks));
        if (closestEpisode?.Snippet.PublishedAtDateTimeOffset != null &&
            closestEpisode.Snippet.PublishedAtDateTimeOffset.Value.Subtract(expectedPublish) < TimeSpan.FromDays(1))
        {
            return closestEpisode;
        }

        return null;
    }

    private async Task<FindEpisodeResponse?> MatchOnExactTitleWithDuration(
        EpisodeModel episode,
        IList<SearchResult> searchResults,
        IndexingContext indexingContext,
        Podcast scoringPodcast)
    {
        var match = MatchOnExactTitle(episode, searchResults);
        if (match == null)
        {
            return null;
        }

        return await ValidateSearchMatchWithDuration(
            episode, match, "episode-title", indexingContext, scoringPodcast, requireStrongScore: true);
    }

    private async Task<FindEpisodeResponse?> ValidateSearchMatchWithDuration(
        EpisodeModel episode,
        SearchResult match,
        string matchKind,
        IndexingContext indexingContext,
        Podcast? scoringPodcast,
        bool requireStrongScore)
    {
        var videoDetails =
            await videoService.GetVideoContentDetails(youTubeService, [match.Id.VideoId], indexingContext);
        var video = videoDetails?.FirstOrDefault();
        if (video == null)
        {
            return null;
        }

        if (!YouTubeVideoDurationMatcher.IsAcceptableDurationMatch(episode.Length, video.GetLength()))
        {
            logger.LogInformation(
                "Rejected {matchKind} match '{episodeTitle}' (length '{episodeLength:g}') with video '{videoTitle}' (length '{videoLength:g}') due to duration mismatch.",
                matchKind, episode.Title, episode.Length, match.Snippet.Title, video.GetLength());
            return null;
        }

        if (requireStrongScore)
        {
            if (scoringPodcast == null)
            {
                return null;
            }

            var candidate = YouTubeEnrichmentCandidate.ToEpisode(match, video);
            if (!YouTubeEnrichmentCandidate.MeetsStrongMatch(episode, candidate, scoringPodcast))
            {
                logger.LogInformation(
                    "Rejected {matchKind} match '{episodeTitle}' because cross-platform score is below threshold.",
                    matchKind, episode.Title);
                return null;
            }
        }

        logger.LogInformation("Matched on {matchKind} '{episodeTitle}'.", matchKind, episode.Title);
        return new FindEpisodeResponse(match, Video: video);
    }

    private SearchResult? MatchOnExactTitle(EpisodeModel episode,
        IList<SearchResult> searchResults)
    {
        var episodeTitle = episode.Title.Trim().ToLower();
        var matchingSearchResult = searchResults.Where(x =>
        {
            var snippetTitle = x.Snippet.Title.Trim().ToLower();
            var contains = snippetTitle == episodeTitle ||
                           snippetTitle.Contains(episodeTitle) ||
                           episodeTitle.Contains(snippetTitle);
            return contains;
        });

        if (matchingSearchResult.Count() == 1)
        {
            return matchingSearchResult.Single();
        }

        if (matchingSearchResult.Any())
        {
            logger.LogInformation("Matched multiple items on episode-title '{episodeTitle}'.", episode.Title);
        }

        return null;
    }

    private bool IsPublishDelayCatalogueMatch(
        EpisodeModel episode,
        SearchResult match,
        TimeSpan youTubePublishDelay,
        IList<Google.Apis.YouTube.v3.Data.Video>? videoDetails,
        Regex? episodeMatchRegex)
    {
        var videoDetail = videoDetails?.SingleOrDefault(x => x.Id == match.Id.VideoId);
        var catalogueEpisode = new EpisodeModel
        {
            Title = match.Snippet.Title,
            ReleaseUtc = match.Snippet.PublishedAtDateTimeOffset?.UtcDateTime ?? DateTime.MinValue,
            Length = videoDetail?.GetLength() ?? episode.Length
        };
        EpisodeServicePresence.SetYouTubeIdentity(catalogueEpisode, match.Id.VideoId);

        var podcast = new Podcast
        {
            ReleaseAuthority = Service.YouTube,
            YouTubePublicationOffset = youTubePublishDelay.Ticks
        };

        if (!platformMatcher.IsCatalogueMatch(episode, catalogueEpisode, podcast, episodeMatchRegex))
        {
            return false;
        }

        if (videoDetail == null)
        {
            return true;
        }

        var matchingVideoLength = videoDetail.GetLength();
        if (!matchingVideoLength.HasValue)
        {
            return false;
        }

        var matchingVideoLengthDifferentTicks =
            Math.Abs((matchingVideoLength.Value - episode.Length).Ticks);
        return matchingVideoLength > MinDurationForPublicationDate &&
               matchingVideoLengthDifferentTicks < VideoDurationToleranceForPublicationDate.Ticks;
    }
}
