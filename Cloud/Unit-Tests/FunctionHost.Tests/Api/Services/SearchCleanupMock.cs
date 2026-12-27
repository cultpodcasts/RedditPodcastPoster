using Azure;
using Azure.Search.Documents;
using Azure.Search.Documents.Models;
using Api.Services.Episodes;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace FunctionHost.Tests.Api.Services;

/// <summary>A real <see cref="EpisodeSearchIndexCleanup"/> over a mocked Azure Search client that records deletes.</summary>
public sealed class SearchCleanupMock
{
    public Mock<SearchClient> Client { get; } = new();

    public SearchCleanupMock()
    {
        Client
            .Setup(c => c.DeleteDocumentsAsync(
                It.IsAny<string>(), It.IsAny<IEnumerable<string>>(), It.IsAny<IndexDocumentsOptions>(),
                It.IsAny<CancellationToken>()))
            .Callback<string, IEnumerable<string>, IndexDocumentsOptions, CancellationToken>(
                (_, keys, _, _) => DeleteBatches.Add(keys.ToArray()))
            .ReturnsAsync(Response.FromValue(
                SearchModelFactory.IndexDocumentsResult([SearchModelFactory.IndexingResult("id", null, true, 200)]),
                Mock.Of<Response>()));
        D1 = Mock.Of<RedditPodcastPoster.EntitySearchIndexer.D1Search.ID1SearchSyncClient>();
        Cleanup = new EpisodeSearchIndexCleanup(Client.Object, D1, NullLogger<EpisodeSearchIndexCleanup>.Instance);
    }

    public EpisodeSearchIndexCleanup Cleanup { get; }

    /// <summary>The D1 sync client the cleanup mirrors deletes to (loose mock; read it with <c>Mock.Get</c>).</summary>
    public RedditPodcastPoster.EntitySearchIndexer.D1Search.ID1SearchSyncClient D1 { get; }

    /// <summary>Every delete call's keys, in order.</summary>
    public List<string[]> DeleteBatches { get; } = [];

    public IEnumerable<string> DeletedKeys => DeleteBatches.SelectMany(batch => batch);

    public void VerifyDelete(Guid id, Times times) =>
        Client.Verify(c => c.DeleteDocumentsAsync(
            "id",
            It.Is<IEnumerable<string>>(keys => keys.Single() == id.ToString()),
            It.IsAny<IndexDocumentsOptions>(),
            It.IsAny<CancellationToken>()), times);
}
