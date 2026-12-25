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

/// <summary>The hero list read (#1991, S3 of #1947): GET hero-curation/episodes returning { episodeIds }.</summary>
public class EdgeApiClientHeroReadRules
{
    private readonly Fixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private HttpStatusCode _status = HttpStatusCode.OK;
    private string _body = "{\"episodeIds\":[]}";
    private HttpRequestMessage? _request;

    public EdgeApiClientHeroReadRules()
    {
        var token = _fixture.Create<string>();
        _mocker.Use<IOptions<ApiOptions>>(
            Options.Create(new ApiOptions { Endpoint = new Uri("https://edge.example.test/") }));
        _mocker.GetMock<IAuth0Client>().Setup(a => a.GetClientToken()).ReturnsAsync(token);
        _mocker.Use(new HttpClient(new CapturingHandler(this), disposeHandler: false));
    }

    [Fact(DisplayName =
        "When the hero-curation route returns episode ids, then the read returns them from a GET to hero-curation/episodes, because that is the contract assumed for the Worker route (Api#428).")]
    public async Task returns_the_ids_from_the_get_route()
    {
        // Arrange
        var ids = new[] { _fixture.Create<Guid>(), _fixture.Create<Guid>() };
        _body = $"{{\"episodeIds\":[\"{ids[0]}\",\"{ids[1]}\"]}}";
        var sut = _mocker.CreateInstance<ApiClient>();

        // Act
        var result = await sut.GetHeroEpisodeIds();

        // Assert
        result.Should().Equal(ids);
        _request!.Method.Should().Be(HttpMethod.Get);
        _request.RequestUri!.AbsolutePath.Should().Be("/hero-curation/episodes");
    }

    [Fact(DisplayName =
        "When the hero-curation route is absent (404), then the read returns no heroes and does not throw, because the Worker route may not be deployed yet.")]
    public async Task not_found_is_no_heroes()
    {
        // Arrange
        _status = HttpStatusCode.NotFound;
        var sut = _mocker.CreateInstance<ApiClient>();

        // Act
        var result = await sut.GetHeroEpisodeIds();

        // Assert
        result.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "When the hero-curation route fails (500), then the read throws, because the caller treats any failure as no heroes and logs it.")]
    public async Task server_error_throws()
    {
        // Arrange
        _status = HttpStatusCode.InternalServerError;
        var sut = _mocker.CreateInstance<ApiClient>();

        // Act
        var act = async () => await sut.GetHeroEpisodeIds();

        // Assert
        await act.Should().ThrowAsync<HttpRequestException>();
    }

    [Fact(DisplayName =
        "A 401 from the hero list read invalidates the cached M2M token it sent, because a rotated secret must be re-minted rather than replayed.")]
    public async Task unauthorized_read_invalidates_the_cached_token()
    {
        // Arrange
        _status = HttpStatusCode.Unauthorized;
        var sut = _mocker.CreateInstance<ApiClient>();

        // Act
        var act = async () => await sut.GetHeroEpisodeIds();
        await act.Should().ThrowAsync<HttpRequestException>();

        // Assert
        _mocker.GetMock<IAuth0Client>().Verify(a => a.InvalidateClientToken(It.IsAny<string>()), Times.Once);
    }

    private sealed class CapturingHandler(EdgeApiClientHeroReadRules owner) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            owner._request = request;
            return Task.FromResult(new HttpResponseMessage(owner._status)
            {
                Content = new StringContent(owner._body, System.Text.Encoding.UTF8, "application/json")
            });
        }
    }

    [Fact(DisplayName =
        "When the token is still being minted and the caller's time runs out, the hero read gives up, because the " +
        "caller's limit covers the token too (#2001).")]
    public async Task token_wait_honours_the_read_timeout()
    {
        // Arrange
        var mint = new TaskCompletionSource<string>();
        _mocker.GetMock<IAuth0Client>().Setup(a => a.GetClientToken()).Returns(mint.Task);
        var sut = _mocker.CreateInstance<ApiClient>();
        using var cancellation = new CancellationTokenSource();

        // Act
        var read = sut.GetHeroEpisodeIds(cancellation.Token);
        await cancellation.CancelAsync();

        // Assert
        await FluentActions.Awaiting(() => read.WaitAsync(TimeSpan.FromSeconds(5)))
            .Should().ThrowAsync<OperationCanceledException>();
    }
}
