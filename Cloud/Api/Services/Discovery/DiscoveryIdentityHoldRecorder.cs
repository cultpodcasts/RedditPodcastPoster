using Microsoft.Extensions.Logging;
using RedditPodcastPoster.Models.Discovery;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.Models.YouTube;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.UrlSubmission.Models;

namespace Api.Services.Discovery;

public class DiscoveryIdentityHoldRecorder(
    IDiscoveryResultsService discoveryResultsService,
    IDiscoveryIdentityHoldStore holdStore,
    IPodcastRepository podcastRepository,
    TimeProvider timeProvider,
    ILogger<DiscoveryIdentityHoldRecorder> logger) : IDiscoveryIdentityHoldRecorder
{
    private const string ChannelPrefix = "youtube-channel:";

    public async Task<DiscoveryIdentityHold> RecordAsync(
        Guid[] documentIds,
        DiscoveryResult result,
        AmbiguousPodcastNameException ambiguity,
        CancellationToken cancellationToken)
    {
        var existing = await holdStore.Get(result.Id, cancellationToken);
        if (existing is { State: not DiscoveryIdentityHoldState.Open })
        {
            logger.LogInformation(
                "DiscoveryIdentityHoldKept: discovery-result '{DiscoveryResultId}' already has a {State} hold; not reopened.",
                result.Id, existing.State);
            return existing;
        }

        var documentId = await FindDocumentId(documentIds, result.Id);
        var podcasts = new List<Podcast>();
        var candidates = new List<DiscoveryIdentityHoldCandidate>();
        foreach (var podcastId in ambiguity.PodcastIds.Distinct())
        {
            var podcast = await podcastRepository.GetPodcast(podcastId);
            if (podcast != null)
            {
                podcasts.Add(podcast);
            }

            candidates.Add(new DiscoveryIdentityHoldCandidate { PodcastId = podcastId, Name = podcast?.Name });
        }

        var youTube = result.Urls.YouTube;
        var hold = existing ?? new DiscoveryIdentityHold
        {
            Id = result.Id,
            CreatedUtc = timeProvider.GetUtcNow().UtcDateTime
        };
        hold.State = DiscoveryIdentityHoldState.Open;
        hold.DiscoveryResultsDocumentId = documentId;
        hold.Candidates = candidates;
        hold.PreselectedPodcastId = DiscoveryIdentityHoldPreselection.Choose(podcasts, result);
        hold.VideoUrl = youTube;
        hold.VideoId = youTube == null ? null : YouTubeIdResolver.Extract(youTube);
        hold.Title = result.EpisodeName;
        hold.ThumbnailUrl = result.ImageUrl;
        hold.ChannelId = result.YouTubeChannelId ?? ChannelIdOf(ambiguity.PodcastName);
        hold.ChannelTitle = result.ShowName;
        await holdStore.Save(hold, cancellationToken);

        logger.LogWarning(
            "DiscoveryIdentityHoldRecorded: discovery-result '{DiscoveryResultId}' on youtube-channel-id '{ChannelId}' is held for a curator choice between podcasts {PodcastIds} (preselected: {Preselected}).",
            result.Id, hold.ChannelId, string.Join(", ", candidates.Select(x => x.PodcastId)),
            hold.PreselectedPodcastId?.ToString() ?? "none");
        return hold;
    }

    private async Task<Guid> FindDocumentId(Guid[] documentIds, Guid resultId)
    {
        var documents = await discoveryResultsService.GetDocuments(documentIds);
        var document = documents.FirstOrDefault(d => d.DiscoveryResults.Any(r => r.Id == resultId));
        if (document != null)
        {
            return document.Id;
        }

        return documentIds.Length == 1
            ? documentIds[0]
            : throw new InvalidOperationException(
                $"Discovery-result '{resultId}' is not in any of the reports {string.Join(", ", documentIds)}.");
    }

    private static string? ChannelIdOf(string ambiguityName) =>
        ambiguityName.StartsWith(ChannelPrefix, StringComparison.Ordinal)
            ? ambiguityName[ChannelPrefix.Length..]
            : null;
}
