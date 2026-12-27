using System.Net;
using System.Net.Http.Headers;
using AutoFixture;
using Azure.Identity;
using FluentAssertions;
using Microsoft.Extensions.Options;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Auth0.Clients;
using RedditPodcastPoster.EdgeApi.Clients;
using RedditPodcastPoster.EdgeApi.Configuration;
using RedditPodcastPoster.EdgeApi.Heroes;
using RedditPodcastPoster.EdgeApi.Identity;
using Xunit;

namespace FunctionHost.Tests.BusinessRules.Identity;

public class EdgeApiClientManagedIdentityRules
{
    private readonly Fixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private readonly List<AuthenticationHeaderValue?> _sent = [];
    private readonly string _entraToken;
    private readonly string _auth0Token;
    private HttpStatusCode _status = HttpStatusCode.OK;
    private bool _identityEnabled = true;

    public EdgeApiClientManagedIdentityRules()
    {
        _entraToken = _fixture.Create<string>();
        _auth0Token = _fixture.Create<string>();
        _mocker.Use<IOptions<ApiOptions>>(
            Options.Create(new ApiOptions { Endpoint = new Uri("https://edge.example.test/") }));
        _mocker.GetMock<IAuth0Client>().Setup(a => a.GetClientToken()).ReturnsAsync(() => _auth0Token);
        _mocker.GetMock<IApiWorkerIdentityToken>().SetupGet(i => i.IsEnabled).Returns(() => _identityEnabled);
        _mocker.GetMock<IApiWorkerIdentityToken>()
            .Setup(i => i.GetToken(It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => _entraToken);
        _mocker.Use(new HttpClient(new RecordingHandler(_sent, () => _status), disposeHandler: false));
    }

    [Fact(DisplayName =
        "When entra:Scope is set, hero promotion sends the managed-identity token and asks Auth0 for nothing, " +
        "because Auth0 M2M tokens are capped.")]
    public async Task append_uses_the_identity_token()
    {
        // Arrange
        var sut = _mocker.CreateInstance<ApiClient>();

        // Act
        await sut.AppendHeroEpisodes([_fixture.Create<Guid>()]);

        // Assert
        _sent.Should().ContainSingle().Which!.Parameter.Should().Be(_entraToken);
        _mocker.GetMock<IAuth0Client>().Verify(a => a.GetClientToken(), Times.Never);
    }

    [Fact(DisplayName = "When entra:Scope is empty, hero promotion sends the Auth0 token, as before.")]
    public async Task append_without_scope_uses_auth0()
    {
        // Arrange
        _identityEnabled = false;
        var sut = _mocker.CreateInstance<ApiClient>();

        // Act
        await sut.AppendHeroEpisodes([_fixture.Create<Guid>()]);

        // Assert
        _sent.Should().ContainSingle().Which!.Parameter.Should().Be(_auth0Token);
    }

    [Fact(DisplayName =
        "A 401 on an identity-token hero promotion fails without touching Auth0, because the rejected token was not Auth0's.")]
    public async Task unauthorized_identity_append_does_not_touch_auth0()
    {
        // Arrange
        _status = HttpStatusCode.Unauthorized;
        var sut = _mocker.CreateInstance<ApiClient>();

        // Act
        var act = async () => await sut.AppendHeroEpisodes([_fixture.Create<Guid>()]);

        // Assert
        await act.Should().ThrowAsync<HttpRequestException>();
        _mocker.GetMock<IAuth0Client>().Verify(a => a.GetClientToken(), Times.Never);
        _mocker.GetMock<IAuth0Client>().Verify(a => a.InvalidateClientToken(It.IsAny<string>()), Times.Never);
    }

    [Fact(DisplayName =
        "When the identity token cannot be got, hero promotion sends nothing, does not fall back to Auth0, and the " +
        "episode pipeline continues.")]
    public async Task identity_failure_does_not_break_the_pipeline_or_fall_back()
    {
        // Arrange
        _mocker.GetMock<IApiWorkerIdentityToken>()
            .Setup(i => i.GetToken(It.IsAny<CancellationToken>()))
            .ThrowsAsync(new CredentialUnavailableException(_fixture.Create<string>()));
        _mocker.Use<IApiClient>(_mocker.CreateInstance<ApiClient>());
        var sut = _mocker.CreateInstance<EdgeHeroEpisodePromoter>();

        // Act
        var act = async () => await sut.PromoteAsync([_fixture.Create<Guid>()]);

        // Assert
        await act.Should().NotThrowAsync();
        _sent.Should().BeEmpty();
        _mocker.GetMock<IAuth0Client>().Verify(a => a.GetClientToken(), Times.Never);
    }

    [Fact(DisplayName =
        "When entra:Scope is set, reading the hero list sends the managed-identity token and asks Auth0 for " +
        "nothing, because the read is a Functions machine call that would otherwise keep using the Auth0 cap.")]
    public async Task hero_read_uses_the_identity_token()
    {
        // Arrange
        var sut = _mocker.CreateInstance<ApiClient>();

        // Act
        await sut.GetHeroEpisodeIds();

        // Assert
        _sent.Should().ContainSingle().Which!.Parameter.Should().Be(_entraToken);
        _mocker.GetMock<IAuth0Client>().Verify(a => a.GetClientToken(), Times.Never);
    }

    [Fact(DisplayName = "When entra:Scope is empty, reading the hero list sends the Auth0 token, as before.")]
    public async Task hero_read_without_scope_uses_auth0()
    {
        // Arrange
        _identityEnabled = false;
        var sut = _mocker.CreateInstance<ApiClient>();

        // Act
        await sut.GetHeroEpisodeIds();

        // Assert
        _sent.Should().ContainSingle().Which!.Parameter.Should().Be(_auth0Token);
    }

    private sealed class RecordingHandler(List<AuthenticationHeaderValue?> sent, Func<HttpStatusCode> status)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            sent.Add(request.Headers.Authorization);
            return Task.FromResult(new HttpResponseMessage(status()) { Content = new StringContent("{}") });
        }
    }
}
