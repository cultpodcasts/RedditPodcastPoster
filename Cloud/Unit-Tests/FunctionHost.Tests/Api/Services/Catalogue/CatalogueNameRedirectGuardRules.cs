using Api.Services.Catalogue;
using FluentAssertions;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.CloudflareRedirect.Models;
using RedditPodcastPoster.CloudflareRedirect.Services;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using Xunit;

namespace FunctionHost.Tests.Api.Services.Catalogue;

/// <summary>#1787: the shared guard every news organisation, TV show and film creation site calls.</summary>
public class CatalogueNameRedirectGuardRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();

    [Fact(DisplayName =
        "When the name is not a live redirect source of its kind, the guard is Clear, so the create goes ahead.")]
    public async Task name_that_is_not_a_redirect_source_is_clear()
    {
        // Arrange
        var name = _fixture.CreateTitle();
        _mocker.GetMock<IRedirectService>()
            .Setup(r => r.FindLiveCatalogueRedirect(CatalogueRedirectKind.NewsOrganisation, name))
            .ReturnsAsync((LiveCatalogueRedirect?)null);
        var sut = _mocker.CreateInstance<CatalogueNameRedirectGuard>();

        // Act
        var check = await sut.Check(CatalogueRedirectKind.NewsOrganisation, name);

        // Assert
        check.IsClear.Should().BeTrue();
        check.Message.Should().BeNull();
    }

    [Theory(DisplayName =
        "When the name is a live redirect source of its kind, the guard is Blocked and its message names the blocking key, where it points and the kind of entity that was refused, so the curator can fix the name or the stale redirect.")]
    [InlineData(CatalogueRedirectKind.NewsOrganisation, "news organisation")]
    [InlineData(CatalogueRedirectKind.TvShow, "TV show")]
    [InlineData(CatalogueRedirectKind.TvShowToNewsShow, "TV show")]
    [InlineData(CatalogueRedirectKind.Film, "film")]
    [InlineData(CatalogueRedirectKind.NewsShow, "news show")]
    public async Task name_that_is_a_redirect_source_is_blocked(CatalogueRedirectKind kind, string noun)
    {
        // Arrange
        var name = _fixture.CreateTitle();
        var key = CatalogueRedirect.KeyFor(kind, name);
        var target = _fixture.CreateTitle();
        _mocker.GetMock<IRedirectService>()
            .Setup(r => r.FindLiveCatalogueRedirect(kind, name))
            .ReturnsAsync(new LiveCatalogueRedirect(key, target));
        var sut = _mocker.CreateInstance<CatalogueNameRedirectGuard>();

        // Act
        var check = await sut.Check(kind, name);

        // Assert
        check.Outcome.Should().Be(CatalogueNameRedirectOutcome.Blocked);
        check.RedirectKey.Should().Be(key);
        check.RedirectTarget.Should().Be(target);
        check.Message.Should().Contain(key).And.Contain(target).And.Contain($"A {noun} created with it");
    }

    [Fact(DisplayName =
        "When the redirect store cannot be read, the guard is Unavailable (never Clear), so a create is refused rather than made blind.")]
    public async Task redirect_store_failure_is_unavailable_not_clear()
    {
        // Arrange
        var name = _fixture.CreateTitle();
        _mocker.GetMock<IRedirectService>()
            .Setup(r => r.FindLiveCatalogueRedirect(It.IsAny<CatalogueRedirectKind>(), It.IsAny<string>()))
            .ThrowsAsync(new HttpRequestException(_fixture.Create<string>()));
        var sut = _mocker.CreateInstance<CatalogueNameRedirectGuard>();

        // Act
        var check = await sut.Check(CatalogueRedirectKind.Film, name);

        // Assert
        check.Outcome.Should().Be(CatalogueNameRedirectOutcome.Unavailable);
        check.IsClear.Should().BeFalse();
        check.Message.Should().Contain("film was not created");
        check.RedirectKey.Should().BeNull();
    }

    [Fact(DisplayName =
        "A caller cancellation while reading the redirect store propagates instead of being reported as an unavailable store.")]
    public async Task cancellation_propagates()
    {
        // Arrange
        _mocker.GetMock<IRedirectService>()
            .Setup(r => r.FindLiveCatalogueRedirect(It.IsAny<CatalogueRedirectKind>(), It.IsAny<string>()))
            .ThrowsAsync(new OperationCanceledException());
        var sut = _mocker.CreateInstance<CatalogueNameRedirectGuard>();

        // Act
        var check = () => sut.Check(CatalogueRedirectKind.NewsOrganisation, _fixture.CreateTitle());

        // Assert
        await check.Should().ThrowAsync<OperationCanceledException>();
    }
}
