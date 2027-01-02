using Api.Dtos;
using Api.Dtos.Extensions;
using Microsoft.Extensions.Logging;
using RedditPodcastPoster.Models.Discovery;
using RedditPodcastPoster.Models.StagedSubmissions;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;

namespace Api.Services.Discovery;

public interface IStagedDiscoveryCardReader
{
    /// <summary>
    /// The Discovery card of each Discovery item, by staged item id (#2333). Reads only. An image, show name or service
    /// link the item does not hold is filled on the passed objects, which are not saved. A failure is logged and answers
    /// no cards, so the items are still readable.
    /// </summary>
    Task<IReadOnlyDictionary<Guid, StagedSubmissionDiscoveryDto>> Read(
        IReadOnlyCollection<StagedSubmission> items, CancellationToken cancellationToken);
}

public class StagedDiscoveryCardReader(
    IDiscoveryResultsRepository discoveryResultsRepository,
    IDiscoveryResultsService discoveryResultsService,
    ILogger<StagedDiscoveryCardReader> logger) : IStagedDiscoveryCardReader
{
    public async Task<IReadOnlyDictionary<Guid, StagedSubmissionDiscoveryDto>> Read(
        IReadOnlyCollection<StagedSubmission> items, CancellationToken cancellationToken)
    {
        var cards = new Dictionary<Guid, StagedSubmissionDiscoveryDto>();
        var picks = items
            .Where(x => x.Source == StagedSubmissionSource.Discovery && x.DiscoveryResultId != null)
            .ToArray();
        if (picks.Length == 0)
        {
            return cards;
        }

        try
        {
            var ids = picks.Select(x => x.DiscoveryResultId!.Value).Distinct().ToArray();
            var results = new Dictionary<Guid, DiscoveryResult>();
            await foreach (var report in discoveryResultsRepository.GetByResultIds(ids)
                               .WithCancellation(cancellationToken))
            {
                foreach (var result in report.DiscoveryResults.Where(x => ids.Contains(x.Id)))
                {
                    results.TryAdd(result.Id, result);
                }
            }

            var info = await discoveryResultsService.GetPodcastInfo(results.Values, cancellationToken);
            var podcasts = info.ToMatchingPodcasts();
            foreach (var pick in picks)
            {
                if (!results.TryGetValue(pick.DiscoveryResultId!.Value, out var result))
                {
                    continue;
                }

                var card = StagedSubmissionDiscoveryDto.From(result.ToDiscoveryResponseItem(podcasts, info));
                cards[pick.Id] = card;
                pick.Scraped.Image ??= result.ImageUrl;
                pick.Scraped.ShowName ??= result.ShowName;
                foreach (var (key, url) in card.Services)
                {
                    pick.Scraped.Services.TryAdd(key, new Uri(url));
                }
            }
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogError(ex, "Reading the Discovery cards of staged items failed.");
        }

        return cards;
    }
}
