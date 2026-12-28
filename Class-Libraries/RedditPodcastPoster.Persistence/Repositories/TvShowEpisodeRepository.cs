using System.Linq.Expressions;
using System.Net;
using Microsoft.Azure.Cosmos;
using Microsoft.Azure.Cosmos.Linq;
using Microsoft.Extensions.Logging;
using RedditPodcastPoster.Models.TvShows;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;

using RedditPodcastPoster.Persistence.Diagnostics;

using RedditPodcastPoster.Persistence.Writes;

namespace RedditPodcastPoster.Persistence.Repositories;

public class TvShowEpisodeRepository(
    Container container,
    ILogger<TvShowEpisodeRepository> logger,
    IPlayableWritePolicy? audit = null)
    : ITvShowEpisodeRepository
{
    private static PartitionKey ToPartitionKey(Guid tvShowId) => new(tvShowId.ToString());

    public async Task<TvShowEpisode?> GetTvShowEpisode(Guid tvShowId, Guid episodeId)
    {
        try
        {
            return await container.ReadItemAsync<TvShowEpisode>(episodeId.ToString(), ToPartitionKey(tvShowId));
        }
        catch (CosmosException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    public Task<ETagged<TvShowEpisode>?> GetTvShowEpisodeWithETag(Guid tvShowId, Guid episodeId) =>
        CataloguePlayableFieldPatchOperations.ReadWithETag<TvShowEpisode>(
            container, episodeId.ToString(), ToPartitionKey(tvShowId));

    public async Task<bool> TryReplace(TvShowEpisode episode, string etag)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(etag);
        if (episode.Id == Guid.Empty || episode.TvShowId == Guid.Empty)
        {
            throw new ArgumentException("TvShowEpisode Id and TvShowId must be set before replace.");
        }

        try
        {
            var stored = await StoredDocument.Read(container, episode.Id.ToString(), ToPartitionKey(episode.TvShowId));
            PlayableWritePolicy.SourceLog(stored, episode);
            if (StoredDocument.Matches(stored, episode, etag))
            {
                PlayableWriteProbe.RecordSkipped(episode.Id);
                return true;
            }

            if (stored is { } document)
            {
                audit?.Append(document, episode);
            }

            var response = await container.ReplaceItemAsync(
                episode,
                episode.Id.ToString(),
                ToPartitionKey(episode.TvShowId),
                new ItemRequestOptions { IfMatchEtag = etag });
            PlayableWriteProbe.Record(episode.Id, response?.RequestCharge ?? 0);
            return true;
        }
        catch (CosmosException ex) when (ex.StatusCode is HttpStatusCode.PreconditionFailed
                                             or HttpStatusCode.NotFound)
        {
            logger.LogWarning(
                "{method}: tv-show episode '{EpisodeId}' changed or was deleted since it was read ({status}).",
                nameof(TryReplace), episode.Id, ex.StatusCode);
            return false;
        }
    }

    public Task<CataloguePlayablePatchOutcome> PatchFields(
        Guid tvShowId,
        Guid episodeId,
        string ifMatchETag,
        CataloguePlayableFieldPatch patch) =>
        CataloguePlayableFieldPatchOperations.Apply(
            container, episodeId.ToString(), ToPartitionKey(tvShowId), ifMatchETag, patch,
            audit, nameof(TvShowEpisode), episodeId);

    public IAsyncEnumerable<TvShowEpisode> GetAll() => GetAllBy(_ => true);

    public Task<int> Count()
    {
        var iterator = container.GetItemQueryIterator<int>(
            new QueryDefinition("SELECT VALUE COUNT(1) FROM c"));

        return CatalogueFeed.Count(
            iterator,
            ex => logger.LogError(ex, "{method}: error counting tv-show episodes.", nameof(Count)));
    }

    public Task<int> Count(Guid tvShowId)
    {
        var iterator = container.GetItemQueryIterator<int>(
            new QueryDefinition("SELECT VALUE COUNT(1) FROM c WHERE c.tvShowId = @tvShowId")
                .WithParameter("@tvShowId", tvShowId.ToString()),
            requestOptions: new QueryRequestOptions { PartitionKey = ToPartitionKey(tvShowId) });

        return CatalogueFeed.Count(
            iterator,
            ex => logger.LogError(
                ex,
                "{method}: error counting tv-show episodes by show-id '{TvShowId}'.",
                nameof(Count),
                tvShowId));
    }

    public IAsyncEnumerable<TvShowEpisode> GetByTvShowId(Guid tvShowId)
    {
        var query = container
            .GetItemLinqQueryable<TvShowEpisode>(requestOptions: new QueryRequestOptions
            {
                PartitionKey = ToPartitionKey(tvShowId)
            })
            .Where(x => x.TvShowId == tvShowId);

        return CatalogueFeed.Read(
            query.ToFeedIterator(),
            ex => logger.LogError(ex, "{method}: error retrieving tv-show episodes.", nameof(GetByTvShowId)));
    }

    public IAsyncEnumerable<TvShowEpisode> GetByTvShowId(
        Guid tvShowId,
        Expression<Func<TvShowEpisode, bool>> selector)
    {
        var query = container
            .GetItemLinqQueryable<TvShowEpisode>(requestOptions: new QueryRequestOptions
            {
                PartitionKey = ToPartitionKey(tvShowId)
            })
            .Where(x => x.TvShowId == tvShowId)
            .Where(selector);

        return CatalogueFeed.Read(
            query.ToFeedIterator(),
            ex => logger.LogError(ex, "{method}: error retrieving filtered tv-show episodes.", nameof(GetByTvShowId)));
    }

    public async Task Save(TvShowEpisode episode)
    {
        if (episode.Id == Guid.Empty || episode.TvShowId == Guid.Empty)
        {
            throw new ArgumentException("TvShowEpisode Id and TvShowId must be set before save.");
        }

        var stored = await StoredDocument.Read(container, episode.Id.ToString(), ToPartitionKey(episode.TvShowId));
        PlayableWritePolicy.SourceLog(stored, episode);
        if (StoredDocument.Matches(stored, episode))
        {
            PlayableWriteProbe.RecordSkipped(episode.Id);
            return;
        }

        if (stored is { } document)
        {
            audit?.Append(document, episode);
        }
        else
        {
            audit?.AppendMovedIn(episode);
        }

        var response = await container.UpsertItemAsync(episode, ToPartitionKey(episode.TvShowId));
        PlayableWriteProbe.Record(episode.Id, response?.RequestCharge ?? 0);
    }

    public async Task Save(IEnumerable<TvShowEpisode> episodes)
    {
        foreach (var episode in episodes)
        {
            await Save(episode);
        }
    }

    public async Task Delete(Guid tvShowId, Guid episodeId)
    {
        await container.DeleteItemAsync<TvShowEpisode>(episodeId.ToString(), ToPartitionKey(tvShowId));
    }

    public async Task<TvShowEpisode?> GetBy(Expression<Func<TvShowEpisode, bool>> selector)
    {
        var query = container
            .GetItemLinqQueryable<TvShowEpisode>(requestOptions: new QueryRequestOptions())
            .Where(selector);

        var iterator = query.ToFeedIterator();
        while (iterator.HasMoreResults)
        {
            foreach (var item in await iterator.ReadNextAsync())
            {
                return item;
            }
        }

        return null;
    }

    public IAsyncEnumerable<TvShowEpisode> GetAllBy(Expression<Func<TvShowEpisode, bool>> selector)
    {
        var query = container
            .GetItemLinqQueryable<TvShowEpisode>(requestOptions: new QueryRequestOptions())
            .Where(selector);

        return CatalogueFeed.Read(
            query.ToFeedIterator(),
            ex => logger.LogError(ex, "{method}: error retrieving tv-show episodes with selector.", nameof(GetAllBy)));
    }

    public IAsyncEnumerable<TProjection> GetAllBy<TProjection>(
        Expression<Func<TvShowEpisode, bool>> selector,
        Expression<Func<TvShowEpisode, TProjection>> projection)
    {
        var query = container
            .GetItemLinqQueryable<TvShowEpisode>(requestOptions: new QueryRequestOptions())
            .Where(selector)
            .Select(projection);

        return CatalogueFeed.Read(
            query.ToFeedIterator(),
            ex => logger.LogError(ex, "{method}: error retrieving projected tv-show episodes.", nameof(GetAllBy)));
    }
}
