using System.Net;
using FluentAssertions;
using Microsoft.Azure.Cosmos;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Persistence.Repositories;

namespace RedditPodcastPoster.Persistence.Tests;

public class StagedSubmissionClaimStoreRules
{
    private readonly AutoMocker _mocker = new();
    private readonly Guid _mine = Guid.NewGuid();
    private readonly Guid _theirs = Guid.NewGuid();

    private StagedSubmissionClaimStore Store => _mocker.CreateInstance<StagedSubmissionClaimStore>();

    private static CosmosException Status(HttpStatusCode status) => new("synthetic", status, 0, string.Empty, 0);

    private void Create(string url, Exception? throws = null)
    {
        var setup = _mocker.GetMock<Container>().Setup(c => c.CreateItemAsync(
            It.Is<StagedSubmissionClaimStore.StagedSubmissionClaim>(x => x.Id == StagedSubmissionClaimStore.ClaimIdFor(url)),
            It.IsAny<PartitionKey?>(), It.IsAny<ItemRequestOptions>(), It.IsAny<CancellationToken>()));
        if (throws != null)
        {
            setup.ThrowsAsync(throws);
        }
        else
        {
            setup.ReturnsAsync(_mocker.GetMock<ItemResponse<StagedSubmissionClaimStore.StagedSubmissionClaim>>().Object);
        }
    }

    private void Read(string url, Guid? heldBy)
    {
        // One response per read, so two claims held by different ids do not share a Resource.
        var response = new AutoMocker().GetMock<ItemResponse<StagedSubmissionClaimStore.StagedSubmissionClaim>>();
        var setup = _mocker.GetMock<Container>().Setup(c => c.ReadItemAsync<StagedSubmissionClaimStore.StagedSubmissionClaim>(
            StagedSubmissionClaimStore.ClaimIdFor(url), It.IsAny<PartitionKey>(), It.IsAny<ItemRequestOptions>(),
            It.IsAny<CancellationToken>()));
        if (heldBy is null)
        {
            setup.ThrowsAsync(Status(HttpStatusCode.NotFound));
            return;
        }

        response.SetupGet(x => x.Resource).Returns(new StagedSubmissionClaimStore.StagedSubmissionClaim
            { Id = StagedSubmissionClaimStore.ClaimIdFor(url), StagedSubmissionId = heldBy.Value });
        setup.ReturnsAsync(response.Object);
    }

    [Fact(DisplayName =
        "A claim is created with a short per-item ttl in the dedicated claims container, with an id that is a hash of the normalised URL so URL characters never reach the Cosmos id.")]
    public async Task claim_is_created_with_a_short_lease()
    {
        // Arrange
        const string url = "https://example.test/a/b?c=d";
        Create(url);

        // Act
        var won = await Store.TryClaim([url], _mine);

        // Assert
        won.Should().BeTrue();
        StagedSubmissionClaimStore.ClaimIdFor(url).Should().MatchRegex("^url:[0-9a-f]{64}$");
        _mocker.GetMock<Container>().Verify(c => c.CreateItemAsync(
            It.Is<StagedSubmissionClaimStore.StagedSubmissionClaim>(x =>
                x.StagedSubmissionId == _mine && x.TimeToLiveSeconds == StagedSubmissionClaimStore.LeaseSeconds),
            It.IsAny<PartitionKey?>(), It.IsAny<ItemRequestOptions>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact(DisplayName =
        "A 409 on a link held by a different staging call loses the claim, and any URL this call had already claimed is released, so a partial claim never blocks the other call.")]
    public async Task conflict_with_another_holder_loses_and_releases_made_claims()
    {
        // Arrange
        const string first = "https://example.test/1";
        const string second = "https://example.test/2";
        var ordered = new[] { first, second }.OrderBy(x => x, StringComparer.Ordinal).ToArray();
        Create(ordered[0]);
        Create(ordered[1], Status(HttpStatusCode.Conflict));
        Read(ordered[1], _theirs);
        Read(ordered[0], _mine);

        // Act
        var won = await Store.TryClaim([first, second], _mine);

        // Assert
        won.Should().BeFalse();
        _mocker.GetMock<Container>().Verify(c => c.DeleteItemAsync<StagedSubmissionClaimStore.StagedSubmissionClaim>(
            StagedSubmissionClaimStore.ClaimIdFor(ordered[0]), It.IsAny<PartitionKey>(), It.IsAny<ItemRequestOptions>(),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact(DisplayName =
        "A 409 on a link already held by the same staged id is a win, so a retry of the same call is not refused.")]
    public async Task conflict_with_the_same_holder_is_a_win()
    {
        // Arrange
        const string url = "https://example.test/retry";
        Create(url, Status(HttpStatusCode.Conflict));
        Read(url, _mine);

        // Act
        var won = await Store.TryClaim([url], _mine);

        // Assert
        won.Should().BeTrue();
    }

    [Fact(DisplayName =
        "Release deletes only a claim this staged id holds, and ignores one held by another call or already expired.")]
    public async Task release_only_deletes_own_claims()
    {
        // Arrange
        const string own = "https://example.test/own";
        const string other = "https://example.test/other";
        Read(own, _mine);
        Read(other, _theirs);

        // Act
        await Store.Release([own, other], _mine);

        // Assert
        _mocker.GetMock<Container>().Verify(c => c.DeleteItemAsync<StagedSubmissionClaimStore.StagedSubmissionClaim>(
            StagedSubmissionClaimStore.ClaimIdFor(own), It.IsAny<PartitionKey>(), It.IsAny<ItemRequestOptions>(),
            It.IsAny<CancellationToken>()), Times.Once);
        _mocker.GetMock<Container>().Verify(c => c.DeleteItemAsync<StagedSubmissionClaimStore.StagedSubmissionClaim>(
            StagedSubmissionClaimStore.ClaimIdFor(other), It.IsAny<PartitionKey>(), It.IsAny<ItemRequestOptions>(),
            It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact(DisplayName =
        "A failure other than a 409 on a later URL releases the claims already made and rethrows, so a partial claim never blocks other calls for the lease.")]
    public async Task non_conflict_failure_releases_made_claims_and_rethrows()
    {
        // Arrange
        const string first = "https://example.test/1";
        const string second = "https://example.test/2";
        var ordered = new[] { first, second }.OrderBy(x => x, StringComparer.Ordinal).ToArray();
        Create(ordered[0]);
        Create(ordered[1], Status(HttpStatusCode.TooManyRequests));
        Read(ordered[0], _mine);

        // Act
        var act = () => Store.TryClaim([first, second], _mine);

        // Assert
        (await act.Should().ThrowAsync<CosmosException>()).Which.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        _mocker.GetMock<Container>().Verify(c => c.DeleteItemAsync<StagedSubmissionClaimStore.StagedSubmissionClaim>(
            StagedSubmissionClaimStore.ClaimIdFor(ordered[0]), It.IsAny<PartitionKey>(), It.IsAny<ItemRequestOptions>(),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact(DisplayName =
        "Release is best effort: a throttled or failing read or delete is logged and swallowed, so cleanup can never change the staging outcome.")]
    public async Task release_failure_is_swallowed()
    {
        // Arrange
        const string url = "https://example.test/throttled";
        _mocker.GetMock<Container>().Setup(c => c.ReadItemAsync<StagedSubmissionClaimStore.StagedSubmissionClaim>(
                StagedSubmissionClaimStore.ClaimIdFor(url), It.IsAny<PartitionKey>(), It.IsAny<ItemRequestOptions>(),
                It.IsAny<CancellationToken>()))
            .ThrowsAsync(Status(HttpStatusCode.ServiceUnavailable));

        // Act
        var act = () => Store.Release([url], _mine);

        // Assert
        await act.Should().NotThrowAsync();
    }
}
