using AutoFixture;
using Azure.Identity;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Auth0.Configuration;
using RedditPodcastPoster.EdgeApi.Configuration;
using RedditPodcastPoster.EdgeApi.Extensions;
using RedditPodcastPoster.EdgeApi.Identity;
using RedditPodcastPoster.EntitySearchIndexer.D1Search;
using Xunit;

namespace Indexer.Tests.BusinessRules;

public class D1SearchManagedIdentityRules
{
    private readonly Fixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private readonly string _entraToken;

    public D1SearchManagedIdentityRules()
    {
        _entraToken = _fixture.Create<string>();
        _mocker.Use(new D1SearchConnection(
            new D1SearchOptions { Enabled = true },
            new ApiOptions { Endpoint = new Uri("https://api.example.test/") },
            new Auth0Options { Domain = string.Empty, Audience = string.Empty, ClientId = string.Empty, ClientSecret = string.Empty },
            usesManagedIdentity: true));
        _mocker.Use(TimeProvider.System);
        _mocker.GetMock<IApiWorkerIdentityToken>().SetupGet(i => i.IsEnabled).Returns(true);
        _mocker.GetMock<IApiWorkerIdentityToken>()
            .Setup(i => i.GetToken(It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => _entraToken);
    }

    private static ServiceProvider Provider(Action<IServiceCollection> register)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["entra:Scope"] = "api://app/.default",
                ["entra:ManagedIdentityClientId"] = Guid.NewGuid().ToString()
            })
            .Build();
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddLogging();
        register(services);
        return services.BuildServiceProvider();
    }

    [Fact(DisplayName =
        "When entra:Scope is set, the D1 writer token is the managed-identity token and no Auth0 token is requested.")]
    public async Task writer_uses_the_identity_token()
    {
        // Arrange
        var sut = _mocker.CreateInstance<D1SearchTokenSource>();

        // Act
        var token = await sut.GetToken(CancellationToken.None);

        // Assert
        token.Should().Be(_entraToken);
        _mocker.GetMock<IHttpClientFactory>().Verify(f => f.CreateClient(It.IsAny<string>()), Times.Never);
    }

    [Fact(DisplayName =
        "When the identity token cannot be got, the D1 writer fails and does not fall back to Auth0.")]
    public async Task writer_does_not_fall_back_to_auth0()
    {
        // Arrange
        _mocker.GetMock<IApiWorkerIdentityToken>()
            .Setup(i => i.GetToken(It.IsAny<CancellationToken>()))
            .ThrowsAsync(new CredentialUnavailableException(_fixture.Create<string>()));
        var sut = _mocker.CreateInstance<D1SearchTokenSource>();

        // Act
        var act = async () => await sut.GetToken(CancellationToken.None);

        // Assert
        await act.Should().ThrowAsync<CredentialUnavailableException>();
        _mocker.GetMock<IHttpClientFactory>().Verify(f => f.CreateClient(It.IsAny<string>()), Times.Never);
    }

    [Theory(DisplayName =
        "The D1 writer needs no Auth0 settings when it uses managed identity, and needs them when it does not.")]
    [InlineData(true)]
    [InlineData(false)]
    public void configured_without_auth0_only_with_managed_identity(bool usesManagedIdentity)
    {
        // Arrange
        var connection = new D1SearchConnection(
            new D1SearchOptions { Enabled = true },
            new ApiOptions { Endpoint = new Uri("https://api.example.test/") },
            new Auth0Options { Domain = string.Empty, Audience = string.Empty, ClientId = string.Empty, ClientSecret = string.Empty },
            usesManagedIdentity: usesManagedIdentity);

        // Act
        var active = connection.IsActive;

        // Assert
        active.Should().Be(usesManagedIdentity);
    }

    [Fact(DisplayName =
        "A host that does not opt in (the consoles) never uses managed identity, even with entra:Scope configured.")]
    public void consoles_never_use_managed_identity()
    {
        // Arrange
        using var provider = Provider(s => s.AddEdgeApiClient(bypassCertificateValidation: false).AddD1SearchSync());

        // Act
        var source = provider.GetRequiredService<IApiWorkerIdentityToken>();

        // Assert
        source.Should().BeOfType<NoApiWorkerIdentityToken>();
    }

    [Theory(DisplayName =
        "The Functions' opt-in to managed identity wins whatever the registration order, so no later registration " +
        "puts them back on Auth0.")]
    [InlineData(true)]
    [InlineData(false)]
    public void functions_use_managed_identity_in_any_order(bool optInFirst)
    {
        // Arrange
        using var provider = Provider(s =>
        {
            if (optInFirst)
            {
                s.AddApiWorkerManagedIdentity();
            }

            s.AddEdgeApiClient(bypassCertificateValidation: false).AddD1SearchSync();
            if (!optInFirst)
            {
                s.AddApiWorkerManagedIdentity();
            }
        });

        // Act
        var source = provider.GetRequiredService<IApiWorkerIdentityToken>();

        // Assert
        source.Should().BeOfType<ManagedIdentityApiWorkerToken>();
        source.IsEnabled.Should().BeTrue();
    }
}
