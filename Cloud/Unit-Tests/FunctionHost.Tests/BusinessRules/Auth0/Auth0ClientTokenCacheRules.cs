using System.Net;
using System.Text;
using AutoFixture;
using FluentAssertions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Moq.AutoMock;
using RedditPodcastPoster.Auth0.Clients;
using RedditPodcastPoster.Auth0.Configuration;
using Xunit;

namespace FunctionHost.Tests.BusinessRules.Auth0;

public class Auth0ClientTokenCacheRules
{
    private const int LifetimeSeconds = 86400;
    private readonly Fixture _fixture = new();
    private readonly FakeTimeProvider _clock = new();
    private readonly AutoMocker _mocker = new();
    private readonly CountingHandler _handler;

    public Auth0ClientTokenCacheRules()
    {
        _handler = new CountingHandler(() => _fixture.Create<string>());
        _mocker.Use<IOptions<Auth0Options>>(Options.Create(new Auth0Options
        {
            Domain = _fixture.Create<string>(),
            Audience = _fixture.Create<string>(),
            ClientId = _fixture.Create<string>(),
            ClientSecret = _fixture.Create<string>()
        }));
        _mocker.Use(new HttpClient(_handler, disposeHandler: false));
        _mocker.Use<TimeProvider>(_clock);
        _mocker.Use<IAuth0ClientTokenCache>(_mocker.CreateInstance<Auth0ClientTokenCache>());
    }

    [Fact(DisplayName =
        "N calls inside the token's validity window mint one Auth0 token, because Auth0 meters every client-credentials grant against a monthly cap (#1917).")]
    public async Task calls_inside_the_validity_window_share_one_mint()
    {
        // Arrange
        var sut = _mocker.CreateInstance<Auth0Client>();

        // Act
        var tokens = new List<string>();
        for (var i = 0; i < 5; i++)
        {
            tokens.Add(await sut.GetClientToken());
            _clock.Advance(TimeSpan.FromMinutes(30));
        }

        // Assert
        _handler.Mints.Should().Be(1);
        tokens.Distinct().Should().ContainSingle();
    }

    [Fact(DisplayName =
        "The token is refreshed once expires_in minus the 60 second skew has passed, because a token about to expire must not reach the Edge API.")]
    public async Task token_is_refreshed_after_expiry_minus_skew()
    {
        // Arrange
        var sut = _mocker.CreateInstance<Auth0Client>();
        var first = await sut.GetClientToken();

        // Act
        _clock.Advance(TimeSpan.FromSeconds(LifetimeSeconds - 61));
        var stillFresh = await sut.GetClientToken();
        _clock.Advance(TimeSpan.FromSeconds(2));
        var refreshed = await sut.GetClientToken();

        // Assert
        stillFresh.Should().Be(first);
        refreshed.Should().NotBe(first);
        _handler.Mints.Should().Be(2);
    }

    [Fact(DisplayName =
        "Concurrent callers on a cold cache share one mint, because a burst of hero promotions must not each spend an Auth0 token.")]
    public async Task concurrent_callers_share_one_mint()
    {
        // Arrange
        var sut = _mocker.CreateInstance<Auth0Client>();
        var release = new TaskCompletionSource();
        _handler.Hold = release.Task;

        // Act
        var calls = Enumerable.Range(0, 8).Select(_ => Task.Run(() => sut.GetClientToken())).ToArray();
        await _handler.FirstRequestSeen;
        release.SetResult();
        var tokens = await Task.WhenAll(calls);

        // Assert
        _handler.Mints.Should().Be(1);
        tokens.Distinct().Should().ContainSingle();
    }

    [Fact(DisplayName =
        "InvalidateClientToken with the cached token (a 401 from the Edge API) drops it, because a rotated secret or rebuilt client must be re-minted on the next call.")]
    public async Task invalidate_forces_a_fresh_mint()
    {
        // Arrange
        var sut = _mocker.CreateInstance<Auth0Client>();
        var first = await sut.GetClientToken();

        // Act
        sut.InvalidateClientToken(first);
        var second = await sut.GetClientToken();

        // Assert
        second.Should().NotBe(first);
        _handler.Mints.Should().Be(2);
    }

    [Fact(DisplayName =
        "A second invalidation carrying the stale token does not discard a fresh token another caller minted, because two 401s on the same stale token must cost one mint, not two.")]
    public async Task stale_token_invalidation_keeps_a_fresh_token()
    {
        // Arrange
        var sut = _mocker.CreateInstance<Auth0Client>();
        var stale = await sut.GetClientToken();
        sut.InvalidateClientToken(stale);
        var fresh = await sut.GetClientToken();

        // Act
        sut.InvalidateClientToken(stale);
        var afterSecondInvalidation = await sut.GetClientToken();

        // Assert
        afterSecondInvalidation.Should().Be(fresh);
        _handler.Mints.Should().Be(2);
    }

    [Fact(DisplayName =
        "Clients with different options never share a cached token, because the cache is keyed by domain, audience and client id and a second Auth0 client must not receive the Edge client's token.")]
    public async Task different_clients_do_not_share_a_slot()
    {
        // Arrange
        var cache = _mocker.Get<IAuth0ClientTokenCache>();
        var keyA = _fixture.Create<string>();
        var keyB = _fixture.Create<string>();

        // Act
        var a = await cache.GetOrMint(keyA, () => Task.FromResult(new MintedAuth0Token(_fixture.Create<string>(), LifetimeSeconds)));
        var b = await cache.GetOrMint(keyB, () => Task.FromResult(new MintedAuth0Token(_fixture.Create<string>(), LifetimeSeconds)));

        // Assert
        b.Should().NotBe(a);
    }

    [Fact(DisplayName =
        "A failed token request is not cached, because the next call must retry Auth0 instead of replaying the failure.")]
    public async Task failure_is_not_cached()
    {
        // Arrange
        var sut = _mocker.CreateInstance<Auth0Client>();
        _handler.FailNext = true;

        // Act
        var failing = async () => await sut.GetClientToken();
        await failing.Should().ThrowAsync<HttpRequestException>();
        var token = await sut.GetClientToken();

        // Assert
        token.Should().NotBeNullOrEmpty();
        _handler.Mints.Should().Be(2);
    }

    private sealed class CountingHandler(Func<string> newToken) : HttpMessageHandler
    {
        private readonly TaskCompletionSource _first = new();
        private int _mints;
        public int Mints => _mints;
        public Task? Hold { get; set; }
        public bool FailNext { get; set; }
        public Task FirstRequestSeen => _first.Task;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Interlocked.Increment(ref _mints);
            _first.TrySetResult();
            if (Hold is not null)
            {
                await Hold;
            }

            if (FailNext)
            {
                FailNext = false;
                return new HttpResponseMessage(HttpStatusCode.InternalServerError);
            }

            var body =
                $"{{\"access_token\":\"{newToken()}\",\"scope\":\"x\",\"expires_in\":{LifetimeSeconds},\"token_type\":\"Bearer\"}}";
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json")
            };
        }
    }
}
