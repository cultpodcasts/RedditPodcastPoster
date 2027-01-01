using Api.Dtos.Mapping;
using Api.Models;
using RedditPodcastPoster.Discovery.Extensions;
using RedditPodcastPoster.Models.Discovery;

namespace Api.Dtos.Extensions;

public static class DiscoveryResultExtensions
{
    public static DiscoveryResponse ToDto(this DiscoveryCurationData data)
    {
        var podcastsLookup = data.Podcasts.ToMatchingPodcasts();

        return new DiscoveryResponse
        {
            Ids = data.Ids,
            Results = data.Results
                .Select(x =>
                {
                    var item = x.ToDiscoveryResponseItem(podcastsLookup, data.Podcasts);
                    item.ReportId = data.ReportIdsByResultId?.TryGetValue(x.Id, out var reportId) == true ? reportId : null;
                    return item;
                })
                .OrderByDescending(x => x.AcceptProbability ?? -1f)
                .ThenBy(x => x.Released),
            HiddenCount = data.HiddenCount,
            AwaitingReview = data.AwaitingReview
                .Select(x => new DiscoveryAwaitingReviewDto
                {
                    Id = x.DocumentId,
                    DiscoveryBegan = x.DiscoveryBegan,
                    ResultCount = x.ResultCount
                })
                .ToArray()
        };
    }

    /// <summary>The one mapping of matching parents, shared by the curation and held-submission reads (#2312).</summary>
    public static Dictionary<Guid, DiscoveryResponse.Item.MatchingPodcast> ToMatchingPodcasts(
        this IReadOnlyDictionary<Guid, DiscoveryPodcastInfo> podcasts) =>
        podcasts.ToDictionary(
            kv => kv.Key,
            kv => new DiscoveryResponse.Item.MatchingPodcast
            {
                Id = kv.Key,
                Name = kv.Value.Name,
                IsVisible = kv.Value.IsVisible,
                VisibleEpisodes = kv.Value.VisibleEpisodes,
                Kind = kv.Value.Kind,
                DefaultSubject = kv.Value.DefaultSubject,
                Language = kv.Value.Language
            });

    public static DiscoveryResponse.Item ToDiscoveryResponseItem(
        this DiscoveryResult item,
        IDictionary<Guid, DiscoveryResponse.Item.MatchingPodcast> podcasts,
        IReadOnlyDictionary<Guid, DiscoveryPodcastInfo>? podcastInfo = null)
    {
        var result = new DiscoveryResponse.Item();
        result.Urls = item.Urls.ToDto();
        result.Released = item.Released;
        result.Description = DiscoveryDescriptionRegex.Apply(item, podcastInfo);
        result.ShowDescription = item.ShowDescription;
        result.EnrichedTimeFromApple = item.EnrichedTimeFromApple;
        result.EnrichedUrlFromSpotify = item.EnrichedUrlFromSpotify;
        result.EpisodeName = item.EpisodeName;
        result.Id = item.Id;
        result.ImageUrl = item.ImageUrl;
        result.Length = item.Length;
        var resultMatchingPodcasts = item.MatchingPodcastIds
            .Select(x =>
            {
                podcasts.TryGetValue(x, out var podcast);
                return podcast;
            })
            .Where(x => x != null)
            .Distinct()
            .ToArray();
        result.MatchingPodcasts = (resultMatchingPodcasts.Any() ? resultMatchingPodcasts : null)!;
        result.ShowName = item.ShowName;
        result.YouTubeChannelId = item.YouTubeChannelId;
        result.SpotifyId = item.SpotifyId;
        result.AppleId = item.AppleId;
        result.YouTubeChannelMembers = item.YouTubeChannelMembers;
        result.YouTubeViews = item.YouTubeViews;
        result.ContainsSyntheticMedia = item.ContainsSyntheticMedia;
        result.Guests = item.Guests;
        result.Subjects = item.Subjects;
        result.SubjectMatches = item.SubjectMatches.ToDtos();
        result.Sources = item.Sources
            .Select(x =>
                x.ConvertEnumByName<RedditPodcastPoster.Models.Discovery.DiscoverService, DiscoveryResponse.Item.DiscoverService>(true))
            .ToArray();
        result.AcceptProbability = item.AcceptProbability;
        result.AutoHidden = item.AutoHidden;
        result.NeedsCurator = item.NeedsCurator;
        return result;
    }
}
