using System.Linq.Expressions;
using System.Text.Json;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.Persistence.Abstractions.Episodes;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.Models.Services;
using RedditPodcastPoster.Models.YouTube;

namespace RedditPodcastPoster.Episodes.TestSupport.Fakes;

public sealed class InMemoryEpisodeRepository : IEpisodeRepository
{
    private readonly Dictionary<(Guid Partition, Guid Id), Episode> _episodes = new();
    private readonly SaveCallRecorder? _saveCallRecorder;

    public InMemoryEpisodeRepository(SaveCallRecorder? saveCallRecorder = null)
    {
        _saveCallRecorder = saveCallRecorder;
    }

    private readonly List<Episode> _savedEpisodes = [];

    public IReadOnlyList<Episode> SavedEpisodes => _savedEpisodes;

    /// <summary>
    /// Runs at the start of each save, so a test can delete the podcast after the save-episodes point-read and before
    /// the save-podcast point-read.
    /// </summary>
    public Action? OnSaving { get; set; }

    /// <summary>
    /// Runs before a delete removes the row. Throw to simulate a Cosmos delete failure; the row stays.
    /// </summary>
    public Action<Guid, Guid>? BeforeDelete { get; set; }

    /// <summary>
    /// As Cosmos does, keeps one row per podcast and episode id, so an episode saved under a second podcast leaves the
    /// first row in place until it is deleted. Set before seeding. Off, a save under another podcast replaces the row.
    /// </summary>
    public bool Partitioned { get; set; }

    private (Guid, Guid) Key(Guid podcastId, Guid episodeId) => (Partitioned ? podcastId : Guid.Empty, episodeId);

    public void Seed(params Episode[] episodes)
    {
        foreach (var episode in episodes)
        {
            _episodes[Key(episode.PodcastId, episode.Id)] = Clone(episode);
        }
    }

    public Task<Episode?> GetEpisode(Guid podcastId, Guid episodeId)
    {
        if (!_episodes.TryGetValue(Key(podcastId, episodeId), out var episode) || episode.PodcastId != podcastId)
        {
            return Task.FromResult<Episode?>(null);
        }

        return Task.FromResult<Episode?>(Clone(episode));
    }

    public string? NextETag { get; set; } = "etag-1";

    /// <summary>The version of one episode, over <see cref="NextETag"/>, to model a row changed since it was read.</summary>
    public Dictionary<Guid, string> ETags { get; } = new();

    /// <summary>When set, the next <see cref="TryReplace"/> returns false and does not write.</summary>
    public bool FailNextReplace { get; set; }

    public List<(Episode Episode, string ETag)> Replaces { get; } = [];

    public Task<ETagged<Episode>?> GetEpisodeWithETag(Guid podcastId, Guid episodeId)
    {
        if (!_episodes.TryGetValue(Key(podcastId, episodeId), out var episode) || episode.PodcastId != podcastId)
        {
            return Task.FromResult<ETagged<Episode>?>(null);
        }

        _lastRead[Key(podcastId, episodeId)] = JsonSerializer.Serialize(episode);
        return Task.FromResult<ETagged<Episode>?>(new ETagged<Episode>(Clone(episode),
            ETags.GetValueOrDefault(episodeId) ?? NextETag ?? "etag-1"));
    }

    public Task<bool> TryReplace(Episode episode, string etag)
    {
        if (FailNextReplace)
        {
            FailNextReplace = false;
            Replaces.Add((Clone(episode), etag));
            return Task.FromResult(false);
        }

        _episodes[Key(episode.PodcastId, episode.Id)] = Clone(episode);
        _savedEpisodes.Add(Clone(episode));
        Replaces.Add((Clone(episode), etag));
        return Task.FromResult(true);
    }

    public Task<int> Count(Guid podcastId) =>
        Task.FromResult(_episodes.Values.Count(x => x.PodcastId == podcastId));

    public Task<int> Count() => Task.FromResult(_episodes.Count);

    public async IAsyncEnumerable<Episode> GetAll()
    {
        foreach (var episode in _episodes.Values.Select(Clone))
        {
            yield return episode;
        }

        await Task.CompletedTask;
    }

    public async IAsyncEnumerable<Episode> GetByPodcastId(Guid podcastId)
    {
        foreach (var episode in _episodes.Values.Where(x => x.PodcastId == podcastId).Select(Clone))
        {
            yield return episode;
        }

        await Task.CompletedTask;
    }

    private readonly List<Expression<Func<Episode, bool>>> _podcastSelectorQueries = [];

    /// <summary>The selectors passed to <see cref="GetByPodcastId(Guid, Expression{Func{Episode, bool}})"/>, in call order.</summary>
    public IReadOnlyList<Expression<Func<Episode, bool>>> PodcastSelectorQueries => _podcastSelectorQueries;

    /// <summary>
    /// How many podcast-scoped selector queries would return <paramref name="probe"/> — lets a test count reads by
    /// the shape of what they select (for example "episodes with a platform id") without inspecting expression text.
    /// </summary>
    public int CountPodcastSelectorQueriesSelecting(Episode probe) =>
        _podcastSelectorQueries.Count(selector => CosmosLinqInMemoryRewriter.ForInMemory(selector).Compile()(probe));

    /// <summary>Number of projected <c>GetByPodcastId</c> reads, so tests can assert a read happens once.</summary>
    public int ProjectedPodcastReads { get; private set; }

    public async IAsyncEnumerable<TProjection> GetByPodcastId<TProjection>(
        Guid podcastId,
        Expression<Func<Episode, bool>> selector,
        Expression<Func<Episode, TProjection>> projection)
    {
        ProjectedPodcastReads++;
        var predicate = CosmosLinqInMemoryRewriter.ForInMemory(selector).Compile();
        var project = CosmosLinqInMemoryRewriter.ForInMemory(projection).Compile();
        foreach (var episode in _episodes.Values
                     .Where(x => x.PodcastId == podcastId)
                     .Where(predicate))
        {
            yield return project(episode);
        }

        await Task.CompletedTask;
    }

    public async IAsyncEnumerable<Episode> GetByPodcastId(
        Guid podcastId,
        Expression<Func<Episode, bool>> selector)
    {
        _podcastSelectorQueries.Add(selector);
        var predicate = CosmosLinqInMemoryRewriter.ForInMemory(selector).Compile();
        foreach (var episode in _episodes.Values
                     .Where(x => x.PodcastId == podcastId)
                     .Where(predicate)
                     .Select(Clone))
        {
            yield return episode;
        }

        await Task.CompletedTask;
    }

    public Task<Episode?> GetMostRecentByPodcastId(Guid podcastId)
    {
        var mostRecent = EpisodeMostRecent.Of(
            _episodes.Values.Where(x => x.PodcastId == podcastId));
        return Task.FromResult(mostRecent is null ? null : Clone(mostRecent));
    }

    public Task Save(Episode entity)
    {
        OnSaving?.Invoke();
        _episodes[Key(entity.PodcastId, entity.Id)] = Clone(entity);
        _savedEpisodes.Add(Clone(entity));
        _saveCallRecorder?.RecordSingle(entity.Id);
        return Task.CompletedTask;
    }

    public List<Guid> RestoredIds { get; } = [];

    public Task Restore(Episode episode)
    {
        RestoredIds.Add(episode.Id);
        return Save(episode);
    }

    public Task Save(IEnumerable<Episode> episodes)
    {
        OnSaving?.Invoke();
        var saved = episodes.Select(Clone).ToList();
        foreach (var episode in saved)
        {
            _episodes[Key(episode.PodcastId, episode.Id)] = episode;
            _savedEpisodes.Add(episode);
        }

        _saveCallRecorder?.RecordBatch(saved.Select(x => x.Id));
        return Task.CompletedTask;
    }

    public Task Delete(Guid podcastId, Guid episodeId)
    {
        BeforeDelete?.Invoke(podcastId, episodeId);
        if (_episodes.TryGetValue(Key(podcastId, episodeId), out var episode) && episode.PodcastId == podcastId)
        {
            _episodes.Remove(Key(podcastId, episodeId));
        }

        return Task.CompletedTask;
    }

    /// <summary>Each row as <see cref="GetEpisodeWithETag"/> last returned it: what its ETag stands for.</summary>
    private readonly Dictionary<(Guid, Guid), string> _lastRead = new();

    /// <summary>Refuses, as Cosmos does, when the row has changed since it was last read with its ETag.</summary>
    public Task<bool> TryDelete(Guid podcastId, Guid episodeId, string etag)
    {
        BeforeDelete?.Invoke(podcastId, episodeId);
        var key = Key(podcastId, episodeId);
        if (!_episodes.TryGetValue(key, out var episode) || episode.PodcastId != podcastId)
        {
            return Task.FromResult(true);
        }

        if (!_lastRead.TryGetValue(key, out var read) || read != JsonSerializer.Serialize(episode))
        {
            return Task.FromResult(false);
        }

        _episodes.Remove(key);
        return Task.FromResult(true);
    }

    /// <summary>Episode ids passed to each <see cref="DeleteMany"/> call, in call order.</summary>
    public List<IReadOnlyList<Guid>> BulkDeletes { get; } = [];

    /// <summary>Runs after each <see cref="DeleteMany"/> call, so a test can add an episode mid-transfer.</summary>
    public Action<Guid>? AfterDeleteMany { get; set; }

    public Task<EpisodeBulkDeleteResult> DeleteMany(Guid podcastId, IReadOnlyCollection<Episode> episodes)
    {
        if (episodes.FirstOrDefault(episode => episode.PodcastId != podcastId) is { } stranger)
        {
            throw new InvalidOperationException(
                $"Episode '{stranger.Id}' belongs to podcast '{stranger.PodcastId}', not '{podcastId}'.");
        }

        BulkDeletes.Add(episodes.Select(episode => episode.Id).ToList());
        var deleted = 0;
        var missing = 0;
        foreach (var episode in episodes)
        {
            BeforeDelete?.Invoke(podcastId, episode.Id);
            if (_episodes.Remove(Key(podcastId, episode.Id)))
            {
                deleted++;
            }
            else
            {
                missing++;
            }
        }

        AfterDeleteMany?.Invoke(podcastId);
        return Task.FromResult(new EpisodeBulkDeleteResult(deleted, missing, 0, 0));
    }

    public Task<Episode?> GetBy(Expression<Func<Episode, bool>> selector)
    {
        var predicate = CosmosLinqInMemoryRewriter.ForInMemory(selector).Compile();
        var match = _episodes.Values.FirstOrDefault(predicate);
        return Task.FromResult(match is null ? null : Clone(match));
    }

    public async IAsyncEnumerable<Episode> GetAllBy(Expression<Func<Episode, bool>> selector)
    {
        var predicate = CosmosLinqInMemoryRewriter.ForInMemory(selector).Compile();
        foreach (var episode in _episodes.Values.Where(predicate).Select(Clone))
        {
            yield return episode;
        }

        await Task.CompletedTask;
    }

    public async IAsyncEnumerable<TProjection> GetAllBy<TProjection>(
        Expression<Func<Episode, bool>> selector,
        Expression<Func<Episode, TProjection>> projection)
    {
        var predicate = CosmosLinqInMemoryRewriter.ForInMemory(selector).Compile();
        var project = CosmosLinqInMemoryRewriter.ForInMemory(projection).Compile();
        foreach (var episode in _episodes.Values.Where(predicate))
        {
            yield return project(episode);
        }

        await Task.CompletedTask;
    }

    public Task PatchGuests(Guid podcastId, Guid episodeId, string[] guests)
    {
        ArgumentNullException.ThrowIfNull(guests);
        if (!_episodes.TryGetValue(Key(podcastId, episodeId), out var episode) || episode.PodcastId != podcastId)
        {
            throw new InvalidOperationException(
                $"Episode {episodeId} not found for podcast {podcastId}.");
        }

        episode.Guests = guests.ToArray();
        return Task.CompletedTask;
    }

    /// <summary>
    /// Mutate the stored row in place without recording a <see cref="Save"/> (surgical patch).
    /// </summary>
    public bool TryMutate(Guid podcastId, Guid episodeId, Action<Episode> mutate)
    {
        ArgumentNullException.ThrowIfNull(mutate);
        if (!_episodes.TryGetValue(Key(podcastId, episodeId), out var episode) || episode.PodcastId != podcastId)
        {
            return false;
        }

        mutate(episode);
        return true;
    }

    public Episode GetStored(Guid episodeId) =>
        Clone(Partitioned
            ? _episodes.Values.Single(x => x.Id == episodeId)
            : _episodes[(Guid.Empty, episodeId)]);

    private static Episode Clone(Episode episode) 
    {
        var clone = new Episode
        {
            Id = episode.Id,
            PodcastId = episode.PodcastId,
            NewsOrganisationId = episode.NewsOrganisationId,
            NewsOrganisationName = episode.NewsOrganisationName,
            AuditLog = episode.AuditLog?.ToList(),
            Title = episode.Title,
            Description = episode.Description,
            ReleaseUtc = episode.ReleaseUtc,
            Length = episode.Length,
            Explicit = episode.Explicit,
            Posted = episode.Posted,
            OldTweeted = episode.OldTweeted,
            TweetPost = episode.TweetPost,
            TweetSkipReason = episode.TweetSkipReason,
            OldBlueskyPosted = episode.OldBlueskyPosted,
            BlueskyPost = episode.BlueskyPost,
            Ignored = episode.Ignored,
            Removed = episode.Removed,
            KeepAsPodcast = episode.KeepAsPodcast,
            ApprovalStatus = episode.ApprovalStatus,
            Subjects = [.. episode.Subjects],
            RemovedSubjects = [.. episode.RemovedSubjects],
            SearchTerms = episode.SearchTerms,
            PodcastName = episode.PodcastName,
            PublisherSearchTerms = episode.PublisherSearchTerms,
            PublisherLanguage = episode.PublisherLanguage,
            Language = episode.Language,
            ParentMetadataVersion = episode.ParentMetadataVersion,
            ParentRemoved = episode.ParentRemoved,
            Guests = episode.Guests?.ToArray(),
            Timestamp = episode.Timestamp,
            Services = episode.Services is { Count: > 0 }
                ? episode.Services.ToDictionary(
                    x => x.Key,
                    x => new ServiceLink { Url = x.Value.Url, Image = x.Value.Image },
                    StringComparer.Ordinal)
                : null,
            Ids = episode.Ids is null
                ? null
                : new EpisodeIds
                {
                    Spotify = episode.Ids.Spotify,
                    Apple = episode.Ids.Apple,
                    YouTube = episode.Ids.YouTube
                },
            AdditionalYouTube = episode.AdditionalYouTube is { Count: > 0 }
                ? episode.AdditionalYouTube.Select(item => new YouTubeAlternate
                {
                    YouTubeId = item.YouTubeId,
                    Url = item.Url,
                    Image = item.Image,
                    Title = item.Title,
                    ChannelId = item.ChannelId,
                    ChannelName = item.ChannelName,
                    Release = item.Release,
                    Length = item.Length,
                    SourceEpisodeId = item.SourceEpisodeId,
                    AddedAt = item.AddedAt
                }).ToList()
                : null
        };
        clone.SetMovedFrom(episode.MovedFrom);
        return clone;
    }
}
