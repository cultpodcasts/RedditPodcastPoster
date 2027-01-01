using Api.Dtos.Extensions;
using Api.Models;
using FluentAssertions;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Discovery;
using Xunit;

namespace FunctionHost.Tests.BusinessRules.Discovery;

/// <summary>A held submission's cards identify their matching parents as curation cards do (#2312).</summary>
public class DiscoveryMatchingPodcastIdentityRules
{
    private readonly DomainTestFixture _fixture = new();

    [Theory(DisplayName =
        "A held submission's matching podcast carries the same id and kind as on the curation page, " +
        "because a curator acts on the podcast by that id.")]
    [InlineData(null)]
    [InlineData("NewsOrganisation")]
    [InlineData("TvShow")]
    public void submission_detail_matching_podcast_carries_id_and_kind(string? kind)
    {
        // Arrange
        var podcastId = _fixture.CreateGuid();
        var result = new DiscoveryResult { Id = _fixture.CreateGuid(), MatchingPodcastIds = [podcastId] };
        var report = new DiscoveryResultsDocument(DateTime.UtcNow, [result]) { SearchSince = "1.00:00:00" };
        var info = new Dictionary<Guid, DiscoveryPodcastInfo>
        {
            [podcastId] = new(_fixture.CreateTitle(), true, 1, kind)
        };
        var submission = new DiscoverySubmission
        {
            Id = _fixture.CreateGuid(),
            SubmitterSubject = _fixture.CreateTitle(),
            DiscoveryResultsDocumentIds = [report.Id]
        };

        // Act
        var dto = new DiscoverySubmissionDetail(submission, [report], info, true).ToDto();

        // Assert
        var match = dto.Reports.Single().Results.Single().MatchingPodcasts.Should().ContainSingle().Subject;
        match.Id.Should().Be(podcastId);
        match.Kind.Should().Be(kind);
        var curated = new DiscoveryCurationData([], [result], info, 0, []).ToDto().Results.Single();
        match.Should().BeEquivalentTo(curated.MatchingPodcasts!.Single());
    }
}
