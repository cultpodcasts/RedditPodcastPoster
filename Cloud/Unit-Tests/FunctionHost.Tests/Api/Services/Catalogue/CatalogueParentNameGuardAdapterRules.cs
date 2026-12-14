using Api.Services.Catalogue;
using FluentAssertions;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.CloudflareRedirect.Models;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.UrlSubmission.Services;
using Xunit;

namespace FunctionHost.Tests.Api.Services.Catalogue;

/// <summary>#1792: the Api's answer to the URL-submit creation sites' <see cref="ICatalogueParentNameGuard"/>.</summary>
public class CatalogueParentNameGuardAdapterRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();

    [Theory(DisplayName =
        "The URL-submit guard asks the shared redirect guard about the matching redirect kind (organisation, TV show, film), so the key and case rules live in one place (#1792).")]
    [InlineData(CatalogueCreationKind.NewsOrganisation, CatalogueRedirectKind.NewsOrganisation)]
    [InlineData(CatalogueCreationKind.TvShow, CatalogueRedirectKind.TvShow)]
    [InlineData(CatalogueCreationKind.Film, CatalogueRedirectKind.Film)]
    public async Task asks_the_shared_guard_for_the_matching_kind(CatalogueCreationKind kind, CatalogueRedirectKind expected)
    {
        // Arrange
        var name = _fixture.CreateTitle();
        var shared = _mocker.GetMock<ICatalogueNameRedirectGuard>();
        var sut = _mocker.CreateInstance<CatalogueParentNameGuardAdapter>();

        // Act
        var check = await sut.Check(kind, name);

        // Assert
        check.IsClear.Should().BeTrue();
        shared.Verify(x => x.Check(expected, name), Times.Once);
    }

    [Theory(DisplayName =
        "A blocked or unavailable answer from the shared redirect guard reaches the URL-submit sites unchanged, with its message, key and target (#1792).")]
    [InlineData(CatalogueNameRedirectOutcome.Blocked, CatalogueParentNameOutcome.Blocked)]
    [InlineData(CatalogueNameRedirectOutcome.Unavailable, CatalogueParentNameOutcome.Unavailable)]
    public async Task relays_blocked_and_unavailable(CatalogueNameRedirectOutcome outcome, CatalogueParentNameOutcome expected)
    {
        // Arrange
        _mocker.GetMock<ICatalogueNameRedirectGuard>()
            .Setup(x => x.Check(It.IsAny<CatalogueRedirectKind>(), It.IsAny<string>()))
            .ReturnsAsync(new CatalogueNameRedirectCheck(outcome, "msg", "k", "t"));
        var sut = _mocker.CreateInstance<CatalogueParentNameGuardAdapter>();

        // Act
        var check = await sut.Check(CatalogueCreationKind.Film, _fixture.CreateTitle());

        // Assert
        check.Should().Be(new CatalogueParentNameCheck(expected, "msg", "k", "t"));
    }

    [Fact(DisplayName =
        "A cancelled token stops the check before the redirect store is read, so a cancelled submit never reaches a write (#1792).")]
    public async Task cancelled_token_stops_before_the_store_is_read()
    {
        // Arrange
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        var sut = _mocker.CreateInstance<CatalogueParentNameGuardAdapter>();

        // Act
        var act = () => sut.Check(CatalogueCreationKind.TvShow, _fixture.CreateTitle(), cts.Token);

        // Assert
        await act.Should().ThrowAsync<OperationCanceledException>();
        _mocker.GetMock<ICatalogueNameRedirectGuard>().Verify(
            x => x.Check(It.IsAny<CatalogueRedirectKind>(), It.IsAny<string>()), Times.Never);
    }
}
