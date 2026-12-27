using Api.Models;
using Microsoft.Extensions.Logging;
using RedditPodcastPoster.Models.ContentKinds;
using RedditPodcastPoster.Models.Social;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.SocialPosting.Episodes;

namespace Api.Services.XPostOrder;

/// <summary>
/// Validates and stores the curator's X posting order (#1990). Every id must be an item that is eligible for an X
/// post right now (the same podcast-episode and catalogue-playable sets the Tweeter ranks, so a held, tweeted,
/// removed or out-of-window item is refused) and the stated kind must match. The list is capped, duplicates are
/// dropped keeping the first position, and a repeat of the same list stores the same order (idempotent).
/// </summary>
public class XPostOrderUpdateService(
    IPodcastEpisodeProvider podcastEpisodeProvider,
    ICataloguePlayableSocialPosts cataloguePlayableSocialPosts,
    IXPostCuratorOrderStore store,
    TimeProvider timeProvider,
    ILogger<XPostOrderUpdateService> logger) : IXPostOrderUpdateService
{
    /// <summary>Largest accepted list; equals the largest daily URL-post cap (100), so no more can ever post in a day.</summary>
    public const int MaxItems = 100;

    public async Task<XPostOrderUpdateResult> UpdateAsync(
        IReadOnlyList<XPostOrderItemRef> items,
        CancellationToken cancellationToken)
    {
        try
        {
            if (items.Count > MaxItems)
            {
                return new XPostOrderUpdateResult(XPostOrderUpdateStatus.BadRequest,
                    $"items must hold at most {MaxItems} entries.");
            }

            var ordered = new List<XPostOrderItemRef>();
            var seen = new HashSet<Guid>();
            foreach (var item in items)
            {
                if (item.Id == Guid.Empty)
                {
                    return new XPostOrderUpdateResult(XPostOrderUpdateStatus.BadRequest, "id must not be empty.");
                }

                if (seen.Add(item.Id))
                {
                    ordered.Add(item);
                }
            }

            if (ordered.Count > 0)
            {
                var eligible = await GetEligibleKinds();
                foreach (var item in ordered)
                {
                    if (!eligible.TryGetValue(item.Id, out var kind))
                    {
                        return new XPostOrderUpdateResult(XPostOrderUpdateStatus.BadRequest,
                            $"Item '{item.Id}' is not eligible for an X post.");
                    }

                    if (kind != item.Kind)
                    {
                        return new XPostOrderUpdateResult(XPostOrderUpdateStatus.BadRequest,
                            $"Item '{item.Id}' is a {kind}, not a {item.Kind}.");
                    }
                }
            }

            await store.Replace(
                ordered.Select(x => new XPostCuratorOrderItem { Id = x.Id, Kind = x.Kind }).ToList(),
                timeProvider.GetUtcNow().UtcDateTime,
                cancellationToken);
            return new XPostOrderUpdateResult(XPostOrderUpdateStatus.Ok);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failure to update the X post curator order.");
            return new XPostOrderUpdateResult(XPostOrderUpdateStatus.Failed);
        }
    }

    private async Task<Dictionary<Guid, string>> GetEligibleKinds()
    {
        var kinds = new Dictionary<Guid, string>();
        foreach (var item in await podcastEpisodeProvider.GetUntweetedPodcastEpisodes(true))
        {
            kinds[item.Episode.Id] = item.ContentKind ?? nameof(ContentKind.Episode);
        }

        foreach (var item in await cataloguePlayableSocialPosts.GetUntweeted())
        {
            kinds[item.Episode.Id] = item.ContentKind ?? nameof(ContentKind.Episode);
        }

        return kinds;
    }
}
