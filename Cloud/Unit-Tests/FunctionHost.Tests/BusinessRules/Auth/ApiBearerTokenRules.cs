using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using Api.Configuration;
using Api.Factories;
using FluentAssertions;
using FunctionHost.Tests.Api;
using Microsoft.Azure.Functions.Worker.Http;
using Microsoft.Extensions.Options;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Auth0.Models;
using RedditPodcastPoster.Auth0.Validators;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using Xunit;

namespace FunctionHost.Tests.BusinessRules.Auth;

public class ApiBearerTokenRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();

    private readonly HostingOptions _hosting = new();

    private ClientPrincipalFactory Sut
    {
        get
        {
            _mocker.Use(Options.Create(_hosting));
            return _mocker.CreateInstance<ClientPrincipalFactory>();
        }
    }

    private string Bearer(string permission)
    {
        var bearer = _fixture.CreateGuid().ToString("N");
        var identity = new ClaimsIdentity([new Claim("permissions", permission)]);
        _mocker.GetMock<IAuth0TokenValidator>()
            .Setup(v => v.GetClaimsPrincipalAsync(bearer))
            .ReturnsAsync(new ValidatedToken(new ClaimsPrincipal(identity), new JwtSecurityToken()));
        return bearer;
    }

    private static string EncodedPrincipal() => Convert.ToBase64String(Encoding.UTF8.GetBytes(
        """{"claims":[{"typ":"permissions","val":"admin"}]}"""));

    private static HttpRequestData Request(params (string Name, string Value)[] headers)
    {
        var (request, _) = HttpTestHelpers.CreateRequestResponse("GET");
        var collection = new HttpHeadersCollection();
        foreach (var (name, value) in headers)
        {
            collection.Add(name, value);
        }

        request.Setup(r => r.Headers).Returns(collection);
        return request.Object;
    }

    [Fact(DisplayName = "A caller is identified by the Authorization bearer token.")]
    public async Task the_bearer_token_identifies_the_caller()
    {
        // Arrange
        var request = Request(("Authorization", $"Bearer {Bearer("curate")}"));

        // Act
        var principal = await Sut.CreateAsync(request);

        // Assert
        principal!.HasScope("curate").Should().BeTrue();
    }

    [Fact(DisplayName = "A request without a bearer token has no caller, whatever other headers it carries.")]
    public async Task other_headers_do_not_identify_a_caller()
    {
        // Arrange
        var request = Request(("X-MS-CLIENT-PRINCIPAL", EncodedPrincipal()));

        // Act
        var principal = await Sut.CreateAsync(request);

        // Assert
        principal.Should().BeNull();
    }

    [Fact(DisplayName = "App Service Authentication support is off unless configured.")]
    public void app_service_authentication_is_off_by_default()
    {
        // Arrange
        var options = new HostingOptions();

        // Act
        var enabled = options.UseAppServiceAuthentication;

        // Assert
        enabled.Should().BeFalse();
    }

    [Fact(DisplayName = "With App Service Authentication on, the principal it supplies identifies the caller.")]
    public async Task the_supplied_principal_identifies_the_caller_when_on()
    {
        // Arrange
        _hosting.UseAppServiceAuthentication = true;
        var request = Request(("X-MS-CLIENT-PRINCIPAL", EncodedPrincipal()));

        // Act
        var principal = await Sut.CreateAsync(request);

        // Assert
        principal!.HasScope("admin").Should().BeTrue();
    }

    [Fact(DisplayName = "With App Service Authentication on, a request without its principal uses the bearer token.")]
    public async Task the_bearer_token_is_used_when_on_without_a_supplied_principal()
    {
        // Arrange
        _hosting.UseAppServiceAuthentication = true;
        var request = Request(("Authorization", $"Bearer {Bearer("curate")}"));

        // Act
        var principal = await Sut.CreateAsync(request);

        // Assert
        principal!.HasScope("curate").Should().BeTrue();
    }

    [Fact(DisplayName =
        "With App Service Authentication on, the principal it supplies is used in preference to a bearer token.")]
    public async Task the_supplied_principal_wins_over_a_bearer_token_when_on()
    {
        // Arrange
        _hosting.UseAppServiceAuthentication = true;
        var request = Request(
            ("X-MS-CLIENT-PRINCIPAL", EncodedPrincipal()),
            ("Authorization", $"Bearer {Bearer("curate")}"));

        // Act
        var principal = await Sut.CreateAsync(request);

        // Assert
        principal!.HasScope("admin").Should().BeTrue();
        principal.HasScope("curate").Should().BeFalse();
    }

    [Fact(DisplayName =
        "With App Service Authentication on, a supplied principal that cannot be read gives no caller, without " +
        "falling back to the bearer token.")]
    public async Task an_unreadable_supplied_principal_gives_no_caller_when_on()
    {
        // Arrange
        _hosting.UseAppServiceAuthentication = true;
        var request = Request(
            ("X-MS-CLIENT-PRINCIPAL", _fixture.CreateTitle()),
            ("Authorization", $"Bearer {Bearer("curate")}"));

        // Act
        var principal = await Sut.CreateAsync(request);

        // Assert
        principal.Should().BeNull();
    }

    [Fact(DisplayName = "An Authorization value that is not a bearer token gives no caller.")]
    public async Task a_non_bearer_authorization_value_gives_no_caller()
    {
        // Arrange
        var request = Request(("Authorization", $"Basic {_fixture.CreateGuid():N}"));

        // Act
        var principal = await Sut.CreateAsync(request);

        // Assert
        principal.Should().BeNull();
    }

    [Fact(DisplayName = "Only the bearer token's permissions apply when other headers are also present.")]
    public async Task only_the_bearer_permissions_apply()
    {
        // Arrange
        var request = Request(
            ("X-MS-CLIENT-PRINCIPAL", EncodedPrincipal()),
            ("Authorization", $"Bearer {Bearer("curate")}"));

        // Act
        var principal = await Sut.CreateAsync(request);

        // Assert
        principal!.HasScope("curate").Should().BeTrue();
        principal.HasScope("admin").Should().BeFalse();
    }
}
