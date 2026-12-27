using RedditPodcastPoster.Models.Discovery;

namespace Api.Dtos.Extensions;

public static class DiscoveryIdentityHoldExtensions
{
    public static DiscoveryIdentityHoldsResponse ToDto(this IReadOnlyList<DiscoveryIdentityHold> holds) =>
        new()
        {
            Count = holds.Count,
            Holds = holds.Select(x => x.ToDto()).ToArray()
        };

    public static DiscoveryIdentityHoldDto ToDto(this DiscoveryIdentityHold hold) =>
        new()
        {
            Id = hold.Id,
            DiscoveryResultsDocumentId = hold.DiscoveryResultsDocumentId,
            CreatedUtc = hold.CreatedUtc,
            VideoId = hold.VideoId,
            VideoUrl = hold.VideoUrl,
            Title = hold.Title,
            ThumbnailUrl = hold.ThumbnailUrl,
            ChannelId = hold.ChannelId,
            ChannelTitle = hold.ChannelTitle,
            Candidates = hold.Candidates
                .Select(x => new DiscoveryIdentityHoldCandidateDto { PodcastId = x.PodcastId, Name = x.Name })
                .ToArray(),
            PreselectedPodcastId = hold.PreselectedPodcastId
        };
}
