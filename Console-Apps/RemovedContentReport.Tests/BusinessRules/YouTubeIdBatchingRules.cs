using FluentAssertions;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RemovedContentReport.Detection;
using Xunit;

namespace RemovedContentReport.Tests.BusinessRules;

public class YouTubeIdBatchingRules
{
    private readonly DomainTestFixture _fixture = new();

    [Fact(DisplayName =
        "Video ids are batched 50 per videos.list call, because one call costs one quota unit whatever the id " +
        "count up to the API limit of 50.")]
    public void ids_are_batched_fifty_per_call()
    {
        // Arrange
        var ids = Enumerable.Range(0, 120).Select(i => $"{_fixture.CreateYouTubeId()}{i}").ToArray();

        // Act
        var batches = YouTubeIdBatching.Batches(ids);

        // Assert
        batches.Select(b => b.Count).Should().Equal(50, 50, 20);
    }

    [Fact(DisplayName =
        "Duplicate and blank ids are dropped before batching, because an id shared by two lookups must cost " +
        "nothing twice.")]
    public void duplicate_and_blank_ids_are_dropped()
    {
        // Arrange
        var id = _fixture.CreateYouTubeId();

        // Act
        var batches = YouTubeIdBatching.Batches([id, id, " ", string.Empty]);

        // Assert
        batches.Should().ContainSingle().Which.Should().Equal(id);
    }
}
