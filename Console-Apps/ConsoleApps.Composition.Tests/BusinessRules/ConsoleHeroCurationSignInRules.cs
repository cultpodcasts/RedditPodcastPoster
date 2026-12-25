using System.Net;
using System.Net.Http.Headers;
using AutoFixture;
using Azure.Core;
using Azure.Identity;
using FluentAssertions;
using Index;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using RedditPodcastPoster.Auth0.Clients;
using RedditPodcastPoster.EdgeApi.Identity;
using RedditPodcastPoster.PodcastServices.Abstractions.Heroes;
using SubmitUrl;
using Xunit;

namespace ConsoleApps.Composition.Tests.BusinessRules;

public class ConsoleHeroCurationSignInRules
{
    private readonly Fixture _fixture = new();
    private readonly Mock<TokenCredential> _credential = new();
    private readonly Mock<IAzureCliCredentialFactory> _factory = new();
    private readonly Mock<IAuth0Client> _auth0 = new();
    private readonly List<(HttpMethod Method, string Path, AuthenticationHeaderValue? Authorization)> _sent = [];
    private readonly string _scope;
    private readonly string _tenantId;
    private readonly string _token;

    public ConsoleHeroCurationSignInRules()
    {
        _scope = $"api://{_fixture.Create<Guid>()}/.default";
        _tenantId = _fixture.Create<Guid>().ToString();
        _token = _fixture.Create<string>();
        _credential
            .Setup(c => c.GetTokenAsync(It.IsAny<TokenRequestContext>(), It.IsAny<CancellationToken>()))
            .Returns(() => new ValueTask<AccessToken>(new AccessToken(_token, DateTimeOffset.UtcNow.AddHours(1))));
        _factory.Setup(f => f.Create(It.IsAny<string?>())).Returns(_credential.Object);
    }

    public static TheoryData<string> Consoles() => new() { nameof(Index), nameof(SubmitUrl) };

    private ServiceProvider Provider(string console, string? scope)
    {
        var services = ConsoleAppCompositionSupport.CreateServiceCollection(
            s =>
            {
                if (console == nameof(Index))
                {
                    s.AddIndexConsoleServices();
                }
                else
                {
                    s.AddSubmitUrlConsoleServices(useRefreshMetaEnricher: false);
                }
            },
            new Dictionary<string, string?> { ["entra:Scope"] = scope, ["entra:TenantId"] = _tenantId });
        services.AddSingleton(_factory.Object);
        services.AddSingleton(_auth0.Object);
        services.ConfigureHttpClientDefaults(b =>
            b.ConfigurePrimaryHttpMessageHandler(() => new RecordingHandler(_sent)));
        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = false });
    }

    [Theory(DisplayName =
        "Index and SubmitUrl promote hero episodes with the signed-in developer's Entra token from the Azure CLI, " +
        "asking Auth0 for nothing, because the consoles' Auth0 application has been deleted.")]
    [MemberData(nameof(Consoles))]
    public async Task hero_promotion_uses_the_developer_sign_in(string console)
    {
        // Arrange
        await using var provider = Provider(console, _scope);
        var sut = provider.GetRequiredService<IHeroEpisodePromoter>();

        // Act
        await sut.PromoteAsync([_fixture.Create<Guid>()]);

        // Assert
        var request = _sent.Should().ContainSingle().Which;
        request.Method.Should().Be(HttpMethod.Post);
        request.Path.Should().Be("/hero-curation/episodes");
        request.Authorization!.Parameter.Should().Be(_token);
        _factory.Verify(f => f.Create(_tenantId));
        _credential.Verify(c => c.GetTokenAsync(
            It.Is<TokenRequestContext>(r => r.Scopes.Single() == _scope), It.IsAny<CancellationToken>()));
        _auth0.Verify(a => a.GetClientToken(), Times.Never);
    }

    [Theory(DisplayName =
        "A console with no entra:Scope sends no hero promotion and does not use Auth0, and the run continues.")]
    [MemberData(nameof(Consoles))]
    public async Task missing_scope_sends_nothing(string console)
    {
        // Arrange
        await using var provider = Provider(console, scope: null);
        var sut = provider.GetRequiredService<IHeroEpisodePromoter>();

        // Act
        var act = async () => await sut.PromoteAsync([_fixture.Create<Guid>()]);

        // Assert
        await act.Should().NotThrowAsync();
        _sent.Should().BeEmpty();
        _auth0.Verify(a => a.GetClientToken(), Times.Never);
    }

    [Theory(DisplayName =
        "A console where the developer is not signed in to the Azure CLI sends no hero promotion and does not " +
        "use Auth0, and the run continues.")]
    [MemberData(nameof(Consoles))]
    public async Task not_signed_in_sends_nothing(string console)
    {
        // Arrange
        _credential
            .Setup(c => c.GetTokenAsync(It.IsAny<TokenRequestContext>(), It.IsAny<CancellationToken>()))
            .Throws(new CredentialUnavailableException(_fixture.Create<string>()));
        await using var provider = Provider(console, _scope);
        var sut = provider.GetRequiredService<IHeroEpisodePromoter>();

        // Act
        var act = async () => await sut.PromoteAsync([_fixture.Create<Guid>()]);

        // Assert
        await act.Should().NotThrowAsync();
        _sent.Should().BeEmpty();
        _auth0.Verify(a => a.GetClientToken(), Times.Never);
    }

    [Theory(DisplayName =
        "A console's developer sign-in is for hero curation only: its search writes stay on their own Auth0 " +
        "client, because the api Worker does not accept a person's token on the search routes.")]
    [MemberData(nameof(Consoles))]
    public async Task search_writes_do_not_use_the_developer_sign_in(string console)
    {
        // Arrange
        await using var provider = Provider(console, _scope);

        // Act
        var searchIdentity = provider.GetRequiredService<IApiWorkerIdentityToken>();

        // Assert
        searchIdentity.IsEnabled.Should().BeFalse();
    }

    private sealed class RecordingHandler(
        List<(HttpMethod, string, AuthenticationHeaderValue?)> sent) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            sent.Add((request.Method, request.RequestUri!.AbsolutePath, request.Headers.Authorization));
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        }
    }
}
