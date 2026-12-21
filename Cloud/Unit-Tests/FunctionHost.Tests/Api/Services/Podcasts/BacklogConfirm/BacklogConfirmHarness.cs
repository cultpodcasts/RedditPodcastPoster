using Api.Models;
using Api.Services.Podcasts;
using Microsoft.Extensions.Time.Testing;
using Moq;
using Microsoft.Extensions.Options;
using Moq.AutoMock;
using RedditPodcastPoster.EntitySearchIndexer.Models;
using RedditPodcastPoster.EntitySearchIndexer.Services;
using RedditPodcastPoster.Episodes.TestSupport.Fakes;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Indexing.Models;
using RedditPodcastPoster.Indexing.Services;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.PodcastServices.Abstractions.Models;

namespace FunctionHost.Tests.Api.Services.Podcasts.BacklogConfirm;

/// <summary>
/// Wires the real backlog-confirm enqueue, processor and status services to in-memory job and hand-off stores, a
/// fake clock and an indexer that models the on-demand budget, so rules exercise the accepted -> running ->
/// completed/failed lifecycle end to end (#1668).
/// </summary>
internal sealed class BacklogConfirmHarness
{
    public DomainTestFixture Fixture { get; } = new();
    public AutoMocker Mocker { get; } = new();
    public FakeTimeProvider Time { get; } = new();
    public InMemoryBacklogConfirmJobStore Jobs { get; } = new();
    public InMemoryIndexPreviewHandoffStore Handoffs { get; } = new();
    public BudgetedBatchIndexer Indexer { get; }
    public BacklogConfirmSyncShimOptions ShimOptions { get; } = new();
    public InMemoryBacklogConfirmQueue Queue { get; } = new();
    public List<Guid[]> SearchPushes { get; } = [];
    public Exception? SearchPushError { get; set; }
    public Guid PodcastId { get; } = Guid.NewGuid();
    public string PodcastName { get; }

    public BacklogConfirmHarness()
    {
        PodcastName = Fixture.CreateTitle();
        Time.SetUtcNow(new DateTimeOffset(DomainTestFixture.UtcDaysAgo(3), TimeSpan.Zero));
        Indexer = new BudgetedBatchIndexer(PodcastId, Handoffs, Time);
        Mocker.Use<TimeProvider>(Time);
        Mocker.Use<IIndexer>(Indexer);
        Mocker.Use<IOptions<BacklogConfirmSyncShimOptions>>(Options.Create(ShimOptions));
        Mocker.Use<IBacklogConfirmJobStore>(Jobs);
        Mocker.Use<IIndexPreviewHandoffStore>(Handoffs);
        Mocker.Use<IPodcastBacklogConfirmQueue>(Queue);
        Mocker.GetMock<IEpisodeSearchIndexerService>()
            .Setup(s => s.IndexEpisodes(It.IsAny<IEnumerable<Guid>>(), It.IsAny<CancellationToken>()))
            .Returns<IEnumerable<Guid>, CancellationToken>((ids, _) =>
            {
                if (SearchPushError is not null)
                {
                    return Task.FromException<EntitySearchIndexerResponse>(SearchPushError);
                }

                SearchPushes.Add(ids.ToArray());
                return Task.FromResult(new EntitySearchIndexerResponse());
            });
    }

    public DateTime Now => Time.GetUtcNow().UtcDateTime;

    public PodcastBacklogConfirmEnqueueService Enqueuer => Mocker.CreateInstance<PodcastBacklogConfirmEnqueueService>();
    public PodcastBacklogConfirmProcessor Processor => Mocker.CreateInstance<PodcastBacklogConfirmProcessor>();
    public PodcastBacklogConfirmStatusService Status => Mocker.CreateInstance<PodcastBacklogConfirmStatusService>();

    /// <summary>Episodes a cold-start preview found: brand new, distinct ids, spread over time.</summary>
    public List<Episode> NewEpisodes(int count) =>
        Enumerable.Range(0, count)
            .Select(i => Fixture.CreateEpisode(e =>
            {
                e.PodcastId = PodcastId;
                e.ReleaseUtc = DomainTestFixture.UtcDaysAgo(10 + i);
            }))
            .ToList();

    /// <summary>The preview a curator ran just now: keeps <paramref name="episodes"/> for the confirm.</summary>
    public Task<DateTime> Preview(IReadOnlyList<Episode> episodes) =>
        Handoffs.Save(PodcastId, episodes, episodes.Count, 0, Now);

    public PodcastBacklogConfirmSyncShim Shim => Mocker.CreateInstance<PodcastBacklogConfirmSyncShim>();

    public Task<PodcastIndexResult?> Inline(
        bool requirePreview = true, bool preferRespondAsync = false) =>
        Shim.TryRunAsync(
            new PodcastBacklogIndexRequest(PodcastName, requirePreview, preferRespondAsync), CancellationToken.None);

    public Task<PodcastBacklogConfirmEnqueueResult> Confirm(bool requirePreview) =>
        Enqueuer.EnqueueAsync(new PodcastBacklogIndexRequest(PodcastName, requirePreview), CancellationToken.None);

    /// <summary>The message the queue holds for the latest accepted confirm.</summary>
    public PodcastBacklogConfirmQueueMessage LastMessage => Queue.Messages[^1];
}

/// <summary>Captures what the accepted confirm sent to the worker queue.</summary>
internal sealed class InMemoryBacklogConfirmQueueFailure : Exception;

internal sealed class InMemoryBacklogConfirmQueue : IPodcastBacklogConfirmQueue
{
    public List<PodcastBacklogConfirmQueueMessage> Messages { get; } = [];
    public bool Fail { get; set; }

    public Task EnqueueAsync(PodcastBacklogConfirmQueueMessage message, CancellationToken cancellationToken)
    {
        // Arrange
        var failure = Fail ? new InMemoryBacklogConfirmQueueFailure() : null;

        // Act
        if (Fail)
        {
            return Task.FromException(failure!);
        }

        Messages.Add(message);
        return Task.CompletedTask;
    }
}

/// <summary>
/// An indexer that models the on-demand index of one batch: a batch larger than <see cref="BudgetEpisodes"/> is cut by
/// the budget and saves nothing; otherwise every episode is enriched and saved by id (a second save of the same id is
/// a merge, never a second episode). Everything else about <see cref="IIndexer"/> is out of scope for these rules.
/// </summary>
internal sealed class BudgetedBatchIndexer(
    Guid podcastId,
    IIndexPreviewHandoffStore handoffs,
    TimeProvider time) : IIndexer
{
    /// <summary>Episodes one on-demand run can enrich inside its budget.</summary>
    public int BudgetEpisodes { get; set; } = int.MaxValue;

    /// <summary>Episode id to how many times a run saved it (more than 1 means a merge on a retry, not a duplicate).</summary>
    public Dictionary<Guid, int> Saved { get; } = new();

    public HashSet<Guid> Enriched { get; } = [];
    public List<Guid[]> Batches { get; } = [];
    public List<IndexingContext> Contexts { get; } = [];

    /// <summary>Called with the 1-based batch number before the run; may throw (a crash or a store error).</summary>
    public Action<int>? BeforeBatch { get; set; }

    /// <summary>What the next runs answer instead of Performed (e.g. AlreadyRunning); null for normal runs.</summary>
    public IndexStatus? ForcedStatus { get; set; }

    /// <summary>Episodes a preview discovers for a confirm that arrives with no live hand-off; null means NotPerformed.</summary>
    public IReadOnlyList<RedditPodcastPoster.Models.Episodes.Episode>? Discoverable { get; set; }

    public int Previews { get; private set; }
    public int NewEpisodesSaved => Saved.Count;

    /// <summary>Set to make a run throw (a store or provider error) instead of answering.</summary>
    public Exception? Failure { get; set; }

    public async Task<IndexResponse> Index(Guid id, IndexingContext indexingContext, bool forceIndex = false)
    {
        Contexts.Add(indexingContext);
        if (Failure is not null)
        {
            throw Failure;
        }

        // Like the real indexer: a context that uses the preview hand-off takes the kept episodes (and discards them on
        // success); a required hand-off that is gone is PreviewExpired, never a catalogue walk.
        IndexPreviewHandoffSnapshot? taken = null;
        if (indexingContext.UseBacklogPreviewHandoff && indexingContext.PreviewedEpisodes is null)
        {
            taken = await handoffs.TryGet(id, time.GetUtcNow().UtcDateTime);
            if (taken is null && indexingContext.RequireBacklogPreviewHandoff)
            {
                return new IndexResponse(IndexStatus.PreviewExpired);
            }
        }

        var batch = indexingContext.PreviewedEpisodes ?? taken?.Episodes ?? [];
        Batches.Add(batch.Select(x => x.Id).ToArray());
        BeforeBatch?.Invoke(Batches.Count);
        if (ForcedStatus is { } forced)
        {
            return new IndexResponse(forced);
        }

        if (batch.Count > BudgetEpisodes)
        {
            return new IndexResponse(IndexStatus.TimedOut);
        }

        foreach (var episode in batch)
        {
            Saved[episode.Id] = Saved.GetValueOrDefault(episode.Id) + 1;
            Enriched.Add(episode.Id);
        }

        if (taken is not null)
        {
            await handoffs.Delete(id, taken.AttemptId);
        }

        return new IndexResponse(
            IndexStatus.Performed,
            batch.Select(x => new IndexedEpisode(x, true, false, false)).ToArray(),
            UsedPreviewHandoff: true);
    }

    public Task<IndexResponse> Index(string podcastName, IndexingContext indexingContext) =>
        throw new NotSupportedException();

    public async Task<IndexPreviewResponse> Preview(string podcastName, IndexingContext indexingContext)
    {
        Previews++;
        if (Discoverable is null)
        {
            return new IndexPreviewResponse(IndexStatus.NotPerformed);
        }

        var expires = await handoffs.Save(
            podcastId, Discoverable, Discoverable.Count, 0, time.GetUtcNow().UtcDateTime);
        return new IndexPreviewResponse(IndexStatus.Performed, Discoverable.Count, 0, expires);
    }

    /// <summary>When set, the name resolves to no indexable podcast (NotFound or NotPerformed).</summary>
    public IndexStatus? ResolveFailure { get; set; }

    public Task<IndexTargetResolution> ResolveTarget(string podcastName) =>
        Task.FromResult(ResolveFailure is { } failure
            ? new IndexTargetResolution(failure, null)
            : new IndexTargetResolution(null, podcastId));
}
