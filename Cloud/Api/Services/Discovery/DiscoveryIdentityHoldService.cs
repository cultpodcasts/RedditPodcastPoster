using Api.Models;
using Microsoft.Extensions.Logging;
using RedditPodcastPoster.Models.Discovery;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.UrlSubmission.Models;

namespace Api.Services.Discovery;

public class DiscoveryIdentityHoldService(
    IDiscoveryIdentityHoldStore holdStore,
    IDiscoveryCurationSubmitService discoveryCurationSubmitService,
    TimeProvider timeProvider,
    ILogger<DiscoveryIdentityHoldService> logger) : IDiscoveryIdentityHoldService
{
    public Task<IReadOnlyList<DiscoveryIdentityHold>> ListOpenAsync(CancellationToken cancellationToken) =>
        holdStore.ListOpen(cancellationToken);

    public async Task<DiscoveryIdentityHoldCommandResult> ResolveAsync(
        Guid holdId, Guid podcastId, CancellationToken cancellationToken)
    {
        var hold = await holdStore.Get(holdId, cancellationToken);
        if (hold == null)
        {
            return new DiscoveryIdentityHoldCommandResult(
                DiscoveryIdentityHoldCommandStatus.NotFound, "Hold was not found (it may have expired).");
        }

        switch (hold.State)
        {
            case DiscoveryIdentityHoldState.Resolved:
                return hold.ResolvedPodcastId == podcastId
                    ? new DiscoveryIdentityHoldCommandResult(DiscoveryIdentityHoldCommandStatus.Accepted)
                    : new DiscoveryIdentityHoldCommandResult(
                        DiscoveryIdentityHoldCommandStatus.Conflict,
                        "The hold was already resolved to a different podcast.");
            case DiscoveryIdentityHoldState.Dismissed:
                return new DiscoveryIdentityHoldCommandResult(
                    DiscoveryIdentityHoldCommandStatus.Conflict, "The hold was dismissed.");
        }

        if (hold.Candidates.All(x => x.PodcastId != podcastId))
        {
            return new DiscoveryIdentityHoldCommandResult(
                DiscoveryIdentityHoldCommandStatus.BadRequest, "The podcast is not one of the hold's candidates.");
        }

        var request = new DiscoverySubmitRequest
        {
            DiscoveryResultsDocumentIds = [hold.DiscoveryResultsDocumentId],
            ResultIds = [hold.Id],
            SelectedPodcastIds = new Dictionary<Guid, Guid> { [hold.Id] = podcastId }
        };
        var submitted = await discoveryCurationSubmitService.RetryItemsAsync(request, cancellationToken);
        if (submitted.Status == DiscoveryCurationSubmitStatus.Conflict)
        {
            return new DiscoveryIdentityHoldCommandResult(
                DiscoveryIdentityHoldCommandStatus.Conflict, "The discovery report is not processed.");
        }

        var item = submitted.Status == DiscoveryCurationSubmitStatus.Ok
            ? submitted.Outcome?.Results.FirstOrDefault(x => x.DiscoveryItemId == hold.Id)
            : null;
        if (item == null || item.Error != null || !IngestedMessages.Contains(item.Message))
        {
            logger.LogWarning(
                "DiscoveryIdentityHoldResolveFailed: discovery-result '{DiscoveryResultId}' chosen podcast '{PodcastId}': {Reason}.",
                hold.Id, podcastId, item?.Error ?? item?.Message ?? submitted.Status.ToString());
            return new DiscoveryIdentityHoldCommandResult(
                DiscoveryIdentityHoldCommandStatus.Failed,
                item?.Error ?? $"The item was not ingested ({item?.Message ?? submitted.Status.ToString()}); the hold is still open.");
        }

        hold.State = DiscoveryIdentityHoldState.Resolved;
        hold.ResolvedPodcastId = podcastId;
        hold.ClosedUtc = timeProvider.GetUtcNow().UtcDateTime;
        await holdStore.Save(hold, cancellationToken);
        logger.LogInformation(
            "DiscoveryIdentityHoldResolved: discovery-result '{DiscoveryResultId}' resolved to podcast '{PodcastId}'.",
            hold.Id, podcastId);
        return new DiscoveryIdentityHoldCommandResult(DiscoveryIdentityHoldCommandStatus.Accepted);
    }

    public async Task<DiscoveryIdentityHoldCommandResult> DismissAsync(Guid holdId, CancellationToken cancellationToken)
    {
        var hold = await holdStore.Get(holdId, cancellationToken);
        if (hold == null)
        {
            return new DiscoveryIdentityHoldCommandResult(
                DiscoveryIdentityHoldCommandStatus.NotFound, "Hold was not found (it may have expired).");
        }

        switch (hold.State)
        {
            case DiscoveryIdentityHoldState.Dismissed:
                return new DiscoveryIdentityHoldCommandResult(DiscoveryIdentityHoldCommandStatus.Accepted);
            case DiscoveryIdentityHoldState.Resolved:
                return new DiscoveryIdentityHoldCommandResult(
                    DiscoveryIdentityHoldCommandStatus.Conflict, "The hold was already resolved.");
        }

        hold.State = DiscoveryIdentityHoldState.Dismissed;
        hold.ClosedUtc = timeProvider.GetUtcNow().UtcDateTime;
        await holdStore.Save(hold, cancellationToken);
        logger.LogInformation(
            "DiscoveryIdentityHoldDismissed: discovery-result '{DiscoveryResultId}' dismissed.", hold.Id);
        return new DiscoveryIdentityHoldCommandResult(DiscoveryIdentityHoldCommandStatus.Accepted);
    }

    /// <summary>
    /// Allow-list of item messages that mean the result was ingested (created, enriched or already stored). Anything
    /// else (an error, another hold, a language or identity decision, different podcasts, no urls) leaves the hold open.
    /// </summary>
    private static readonly HashSet<string> IngestedMessages =
    [
        nameof(DiscoverySubmitResultState.CreatedPodcastAndEpisode),
        nameof(DiscoverySubmitResultState.CreatedEpisode),
        nameof(DiscoverySubmitResultState.EnrichedPodcastAndEpisode),
        nameof(DiscoverySubmitResultState.EnrichedPodcastAndCreatedEpisode),
        nameof(DiscoverySubmitResultState.EpisodeAlreadyExists),
        nameof(DiscoverySubmitResultState.EnrichedPodcast),
        nameof(DiscoverySubmitResultState.EnrichedEpisode)
    ];
}
