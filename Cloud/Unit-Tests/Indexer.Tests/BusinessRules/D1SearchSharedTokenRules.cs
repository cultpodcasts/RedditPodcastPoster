using System.Net;
using System.Text;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Auth0.Configuration;
using RedditPodcastPoster.EdgeApi.Configuration;
using RedditPodcastPoster.EntitySearchIndexer.D1Search;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Search;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using Xunit;

namespace Indexer.Tests.BusinessRules;

/// <summary>The D1 writer's Auth0 token is shared between processes through a store (#1918).</summary>
public class D1SearchSharedTokenRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private readonly TokenIssuer _issuer;
    private readonly D1SearchOptions _d1;
    private readonly Auth0Options _auth0;
    private DateTimeOffset _now = new(DomainTestFixture.UtcToday, TimeSpan.Zero);
    private D1SearchWriterToken? _stored;

    public D1SearchSharedTokenRules()
    {
        _issuer = new TokenIssuer(_fixture);
        _d1 = new D1SearchOptions
        {
            Enabled = true,
            ClientId = _fixture.CreateTitle(),
            ClientSecret = _fixture.CreateTitle()
        };
        _auth0 = new Auth0Options
        {
            Domain = "auth.example.test",
            Audience = "https://api.example.test/",
            ClientId = _fixture.CreateTitle(),
            ClientSecret = _fixture.CreateTitle()
        };
        _mocker.Use(new D1SearchConnection(
            _d1, new ApiOptions { Endpoint = new Uri("https://api.example.test/") }, _auth0));
        _mocker.GetMock<TimeProvider>().Setup(x => x.GetUtcNow()).Returns(() => _now);
        _mocker.GetMock<IHttpClientFactory>()
            .Setup(f => f.CreateClient(D1SearchTokenSource.HttpClientName))
            .Returns(() => new HttpClient(_issuer, disposeHandler: false));
        _mocker.GetMock<ID1SearchWriterTokenStore>()
            .Setup(x => x.GetAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => _stored);
        _mocker.GetMock<ID1SearchWriterTokenStore>()
            .Setup(x => x.SaveAsync(It.IsAny<D1SearchWriterToken>(), It.IsAny<CancellationToken>()))
            .Callback<D1SearchWriterToken, CancellationToken>((token, _) => _stored = token)
            .Returns(Task.CompletedTask);
    }

    /// <summary>A new instance is what a new process has: an empty memory cache and the same store.</summary>
    private D1SearchTokenSource NewProcess() => _mocker.CreateInstance<D1SearchTokenSource>();

    [Fact(DisplayName =
        "When another process has already obtained the D1 writer token, then a new process uses it and does not ask " +
        "Auth0, because Auth0 meters M2M token issues.")]
    public async Task new_process_reuses_the_stored_token()
    {
        // Arrange
        var first = await NewProcess().GetToken(CancellationToken.None);

        // Act
        var second = await NewProcess().GetToken(CancellationToken.None);

        // Assert
        second.Should().Be(first);
        _issuer.Issued.Should().ContainSingle();
    }

    [Fact(DisplayName =
        "When a token is issued, then it is stored with its expiry and a lifetime equal to the token's, because " +
        "Cosmos must delete an expired credential.")]
    public async Task issued_token_is_stored_until_it_expires()
    {
        // Arrange
        var sut = NewProcess();

        // Act
        var token = await sut.GetToken(CancellationToken.None);

        // Assert
        _stored!.AccessToken.Should().Be(token);
        _stored.ExpiresUtc.Should().Be(_now.AddSeconds(_issuer.ExpiresIn));
        _stored.TimeToLiveSeconds.Should().Be(_issuer.ExpiresIn);
    }

    [Fact(DisplayName =
        "When the stored token is within five minutes of expiry, then a new one is requested and replaces it, because " +
        "a token must not expire during a write.")]
    public async Task stored_token_near_expiry_is_replaced()
    {
        // Arrange
        var first = await NewProcess().GetToken(CancellationToken.None);
        _now = _now.AddSeconds(_issuer.ExpiresIn).AddMinutes(-5);

        // Act
        var second = await NewProcess().GetToken(CancellationToken.None);

        // Assert
        second.Should().NotBe(first);
        _stored!.AccessToken.Should().Be(second);
    }

    [Fact(DisplayName =
        "When the stored token was issued for another client, tenant or audience, then it is not used, because it " +
        "would not be this writer's token.")]
    public async Task stored_token_for_another_client_is_not_used()
    {
        // Arrange
        var first = await NewProcess().GetToken(CancellationToken.None);
        _d1.ClientId = _fixture.CreateTitle();
        _mocker.Use(new D1SearchConnection(
            _d1, new ApiOptions { Endpoint = new Uri("https://api.example.test/") }, _auth0));

        // Act
        var second = await NewProcess().GetToken(CancellationToken.None);

        // Assert
        second.Should().NotBe(first);
        _issuer.Issued.Should().HaveCount(2);
    }

    [Fact(DisplayName =
        "When the api Worker rejects the token, then the same stored token is not taken again and the new token " +
        "replaces it, because a 401 means the cached token is no good.")]
    public async Task rejected_token_is_not_read_back()
    {
        // Arrange
        var sut = NewProcess();
        var rejected = await sut.GetToken(CancellationToken.None);

        // Act
        sut.Invalidate();
        var replacement = await sut.GetToken(CancellationToken.None);

        // Assert
        replacement.Should().NotBe(rejected);
        _stored!.AccessToken.Should().Be(replacement);
    }

    [Fact(DisplayName =
        "When the token is rejected and another process has since stored a different one, then that one is used and " +
        "Auth0 is not asked, because one new token serves every process.")]
    public async Task rejected_token_takes_a_newer_stored_token()
    {
        // Arrange
        var slow = NewProcess();
        await slow.GetToken(CancellationToken.None);
        var other = NewProcess();
        await other.GetToken(CancellationToken.None);
        other.Invalidate();
        var newer = await other.GetToken(CancellationToken.None);

        // Act
        slow.Invalidate();
        var taken = await slow.GetToken(CancellationToken.None);

        // Assert
        taken.Should().Be(newer);
        _issuer.Issued.Should().HaveCount(2);
    }

    [Fact(DisplayName =
        "When the token store cannot be read or written, then a token is still obtained from Auth0 and kept in " +
        "memory, because a store failure must never break indexing.")]
    public async Task store_failure_falls_back_to_requesting_a_token()
    {
        // Arrange
        _mocker.GetMock<ID1SearchWriterTokenStore>()
            .Setup(x => x.GetAsync(It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException(_fixture.CreateTitle()));
        _mocker.GetMock<ID1SearchWriterTokenStore>()
            .Setup(x => x.SaveAsync(It.IsAny<D1SearchWriterToken>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException(_fixture.CreateTitle()));
        var sut = NewProcess();

        // Act
        var first = await sut.GetToken(CancellationToken.None);
        var second = await sut.GetToken(CancellationToken.None);

        // Assert
        first.Should().Be(_issuer.Issued.Single());
        second.Should().Be(first);
    }

    [Fact(DisplayName =
        "When Auth0 issues a token, then it is logged once at Warning, and a reused token is not, because production " +
        "drops Information here and these lines count the metered issues.")]
    public async Task issued_token_is_logged_at_warning()
    {
        // Arrange
        await NewProcess().GetToken(CancellationToken.None);

        // Act
        await NewProcess().GetToken(CancellationToken.None);

        // Assert
        _mocker.GetMock<ILogger<D1SearchTokenSource>>().Invocations
            .Where(i => i.Method.Name == nameof(ILogger.Log))
            .Select(i => (LogLevel)i.Arguments[0]!)
            .Should().Equal(LogLevel.Warning);
    }

    [Fact(DisplayName =
        "When the token store does not answer, then it is abandoned after ten seconds and a token is obtained from " +
        "Auth0, because a slow store must not stall indexing.")]
    public async Task slow_store_falls_back_to_requesting_a_token()
    {
        // Arrange
        _mocker.GetMock<ID1SearchWriterTokenStore>()
            .Setup(x => x.GetAsync(It.IsAny<CancellationToken>()))
            .Returns<CancellationToken>(async ct =>
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, ct);
                return null;
            });
        var sut = NewProcess();

        // Act
        var token = await sut.GetToken(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(60));

        // Assert
        token.Should().Be(_issuer.Issued.Single());
    }

    [Fact(DisplayName =
        "When the token is stored, read back and the store fails, then no log message contains the token or the " +
        "client secret, because both are credentials.")]
    public async Task token_and_secret_are_never_logged()
    {
        // Arrange
        await NewProcess().GetToken(CancellationToken.None);
        _mocker.GetMock<ID1SearchWriterTokenStore>()
            .Setup(x => x.SaveAsync(It.IsAny<D1SearchWriterToken>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException(_issuer.Issued[0]));
        var sut = NewProcess();
        await sut.GetToken(CancellationToken.None);
        sut.Invalidate();

        // Act
        await sut.GetToken(CancellationToken.None);

        // Assert
        var logged = _mocker.GetMock<ILogger<D1SearchTokenSource>>().Invocations
            .Where(i => i.Method.Name == nameof(ILogger.Log))
            .Select(i => $"{i.Arguments[2]} {i.Arguments[3]}")
            .ToList();
        logged.Should().NotBeEmpty();
        logged.Should().NotContain(m =>
            m.Contains(_d1.ClientSecret) || _issuer.Issued.Any(t => m.Contains(t)));
    }

    /// <summary>Stands in for Auth0's /oauth/token, issuing a different token each time.</summary>
    private sealed class TokenIssuer(DomainTestFixture fixture) : HttpMessageHandler
    {
        public List<string> Issued { get; } = [];
        public int ExpiresIn { get; } = 86400;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var token = fixture.CreateGuid().ToString("N");
            Issued.Add(token);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    $$"""{"access_token":"{{token}}","expires_in":{{ExpiresIn}}}""", Encoding.UTF8, "application/json")
            });
        }
    }
}
