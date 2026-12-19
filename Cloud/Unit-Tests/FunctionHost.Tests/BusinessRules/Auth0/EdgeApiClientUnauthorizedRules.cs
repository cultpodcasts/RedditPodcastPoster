using System.Net;
using AutoFixture;
using FluentAssertions;
using Microsoft.Extensions.Options;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Auth0.Clients;
using RedditPodcastPoster.EdgeApi.Clients;
using RedditPodcastPoster.EdgeApi.Configuration;
using Xunit;

namespace FunctionHost.Tests.BusinessRules.Auth0;

public class EdgeApiClientUnauthorizedRules
{
    private readonly Fixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private readonly string _token;
    private HttpStatusCode _status = HttpStatusCode.OK;

    public EdgeApiClientUnauthorizedRules()
    {
        _token = _fixture.Create<string>();
        _mocker.Use<IOptions<ApiOptions>>(
            Options.Create(new ApiOptions { Endpoint = new Uri("https://edge.example.test/") }));
        _mocker.GetMock<IAuth0Client>().Setup(a => a.GetClientToken()).ReturnsAsync(() => _token);
        _mocker.Use(new HttpClient(new StatusHandler(() => _status), disposeHandler: false));
    }

    [Fact(DisplayName =
        "A 401 from the hero-curation endpoint invalidates the cached M2M token it sent, because a rotated secret or rebuilt Auth0 client must be re-minted rather than replayed.")]
    public async Task unauthorized_append_invalidates_the_cached_token()
    {
        // Arrange
        _status = HttpStatusCode.Unauthorized;
        var sut = _mocker.CreateInstance<ApiClient>();

        // Act
        var act = async () => await sut.AppendHeroEpisodes([_fixture.Create<Guid>()]);
        await act.Should().ThrowAsync<HttpRequestException>();

        // Assert
        _mocker.GetMock<IAuth0Client>().Verify(a => a.InvalidateClientToken(_token), Times.Once);
    }

    [Fact(DisplayName =
        "A successful hero-curation call keeps the cached M2M token, because only a 401 means the token was rejected.")]
    public async Task successful_append_keeps_the_cached_token()
    {
        // Arrange
        var sut = _mocker.CreateInstance<ApiClient>();

        // Act
        await sut.AppendHeroEpisodes([_fixture.Create<Guid>()]);

        // Assert
        _mocker.GetMock<IAuth0Client>().Verify(a => a.InvalidateClientToken(It.IsAny<string>()), Times.Never);
    }

    private sealed class StatusHandler(Func<HttpStatusCode> status) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage(status()) { Content = new StringContent("{}") });
    }
}
