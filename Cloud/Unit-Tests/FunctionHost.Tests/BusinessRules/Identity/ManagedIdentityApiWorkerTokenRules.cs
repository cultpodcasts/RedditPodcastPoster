using AutoFixture;
using Azure.Core;
using Azure.Identity;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.EdgeApi.Identity;
using Xunit;

namespace FunctionHost.Tests.BusinessRules.Identity;

public class ManagedIdentityApiWorkerTokenRules
{
    private readonly Fixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private readonly EntraOptions _options;
    private readonly string _token;

    public ManagedIdentityApiWorkerTokenRules()
    {
        _token = _fixture.Create<string>();
        _options = new EntraOptions
        {
            Scope = $"api://{_fixture.Create<Guid>()}/.default",
            ManagedIdentityClientId = _fixture.Create<Guid>().ToString()
        };
        _mocker.Use<IOptions<EntraOptions>>(Options.Create(_options));
        _mocker.GetMock<TokenCredential>()
            .Setup(c => c.GetTokenAsync(It.IsAny<TokenRequestContext>(), It.IsAny<CancellationToken>()))
            .Returns(() => ValueTask.FromResult(new AccessToken(_token, DateTimeOffset.UtcNow.AddHours(1))));
        _mocker.GetMock<IManagedIdentityCredentialFactory>()
            .Setup(f => f.Create(It.IsAny<string>()))
            .Returns(() => _mocker.Get<TokenCredential>());
    }

    private ManagedIdentityApiWorkerToken Sut() => _mocker.CreateInstance<ManagedIdentityApiWorkerToken>();

    private IReadOnlyList<(LogLevel Level, string Message)> Logged() =>
        _mocker.GetMock<ILogger<ManagedIdentityApiWorkerToken>>().Invocations
            .Where(i => i.Method.Name == nameof(ILogger.Log))
            .Select(i => ((LogLevel)i.Arguments[0]!, i.Arguments[2]!.ToString()!))
            .ToList();

    [Fact(DisplayName =
        "When entra:Scope is set, the api Worker token is the user-assigned managed identity's Entra token for that " +
        "scope, from one credential per process, because Azure.Identity does the caching.")]
    public async Task scope_set_returns_the_managed_identity_token_from_one_credential()
    {
        // Arrange
        var sut = Sut();

        // Act
        var first = await sut.GetToken(CancellationToken.None);
        var second = await sut.GetToken(CancellationToken.None);

        // Assert
        sut.IsEnabled.Should().BeTrue();
        first.Should().Be(_token);
        second.Should().Be(_token);
        _mocker.GetMock<IManagedIdentityCredentialFactory>()
            .Verify(f => f.Create(_options.ManagedIdentityClientId!), Times.Once);
        _mocker.GetMock<TokenCredential>().Verify(c => c.GetTokenAsync(
            It.Is<TokenRequestContext>(r => r.Scopes.Single() == _options.Scope), It.IsAny<CancellationToken>()));
    }

    [Theory(DisplayName =
        "When entra:Scope does not start with api:// (absent, empty, off), managed identity is not used, because " +
        "Key Vault cannot hold a blank value and the rollback needs a value that switches it off.")]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("off")]
    [InlineData("OFF")]
    [InlineData("disabled")]
    [InlineData("https://api.example.test/.default")]
    public void a_value_that_is_not_an_api_scope_means_auth0(string? scope)
    {
        // Arrange
        _options.Scope = scope;
        var sut = Sut();

        // Act
        var enabled = sut.IsEnabled;

        // Assert
        enabled.Should().BeFalse();
        _mocker.GetMock<IManagedIdentityCredentialFactory>().Verify(f => f.Create(It.IsAny<string>()), Times.Never);
    }

    [Theory(DisplayName =
        "An api:// scope switches managed identity on whatever its case or surrounding space, because a pasted " +
        "secret value must not silently leave the Functions on Auth0.")]
    [InlineData("API://app/.default")]
    [InlineData("  api://app/.default  ")]
    public void an_api_scope_switches_on(string scope)
    {
        // Arrange
        _options.Scope = scope;
        var sut = Sut();

        // Act
        var enabled = sut.IsEnabled;

        // Assert
        enabled.Should().BeTrue();
    }

    [Theory(DisplayName =
        "The token source in use is logged once per process at Warning, because production drops Information and " +
        "the switch must be verifiable after a deploy.")]
    [InlineData(true, "managed identity")]
    [InlineData(false, "Auth0")]
    public void token_source_is_logged_once_at_warning(bool hasScope, string expectedSource)
    {
        // Arrange
        if (!hasScope)
        {
            _options.Scope = string.Empty;
        }

        var sut = Sut();

        // Act
        _ = sut.IsEnabled;
        _ = sut.IsEnabled;

        // Assert
        Logged().Should().ContainSingle()
            .Which.Should().Match<(LogLevel Level, string Message)>(l =>
                l.Level == LogLevel.Warning && l.Message.Contains(expectedSource));
    }

    [Fact(DisplayName =
        "A managed identity failure is logged at Warning and thrown to the caller, because there is no silent " +
        "fallback to Auth0 while entra:Scope is set.")]
    public async Task failure_is_logged_at_warning_and_thrown()
    {
        // Arrange
        _mocker.GetMock<TokenCredential>()
            .Setup(c => c.GetTokenAsync(It.IsAny<TokenRequestContext>(), It.IsAny<CancellationToken>()))
            .Returns(() => throw new CredentialUnavailableException(_fixture.Create<string>()));
        var sut = Sut();

        // Act
        var act = async () => await sut.GetToken(CancellationToken.None);

        // Assert
        await act.Should().ThrowAsync<CredentialUnavailableException>();
        Logged().Should().Contain(l => l.Level == LogLevel.Warning && l.Message.Contains("could not get an Entra token"));
    }

    [Fact(DisplayName = "The Entra token is never written to the log, because it is a credential.")]
    public async Task token_is_never_logged()
    {
        // Arrange
        var sut = Sut();

        // Act
        await sut.GetToken(CancellationToken.None);

        // Assert
        Logged().Should().NotContain(l => l.Message.Contains(_token));
    }

    [Fact(DisplayName =
        "A scope without the identity's client id is an error, not a guess at another identity, because the " +
        "Function apps only have a user-assigned identity.")]
    public async Task scope_without_client_id_fails()
    {
        // Arrange
        _options.ManagedIdentityClientId = string.Empty;
        var sut = Sut();

        // Act
        var act = async () => await sut.GetToken(CancellationToken.None);

        // Assert
        await act.Should().ThrowAsync<InvalidOperationException>();
        _mocker.GetMock<IManagedIdentityCredentialFactory>().Verify(f => f.Create(It.IsAny<string>()), Times.Never);
    }
}
