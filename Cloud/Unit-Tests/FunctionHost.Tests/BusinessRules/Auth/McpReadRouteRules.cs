using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Security.Claims;
using System.Security.Cryptography;
using Api.Configuration;
using Api.Factories;
using Api.Handlers;
using Api.Handlers.EliminationTerms;
using Api.Handlers.TitleCasingRules;
using Api.Models;
using Azure.Diagnostics;
using FluentAssertions;
using FunctionHost.Tests.Api;
using Microsoft.Azure.Functions.Worker.Http;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Auth0.Configuration;
using RedditPodcastPoster.Auth0.Validators;
using RedditPodcastPoster.DependencyInjection;
using Xunit;

namespace FunctionHost.Tests.BusinessRules.Auth;

/// <summary>Real tokens, validator and principal factory, so audience and permission rules are tested together.</summary>
public class McpReadRouteRules
{
    private const string ApiAudience = "https://api.example.test/";
    private const string McpAudience = "https://api.example.test/mcp";
    private const string UserInfo = "https://tenant.example.test/userinfo";
    private const string Issuer = "https://tenant.example.test/";

    public enum Route
    {
        EliminationTerms,
        TitleCasingRules
    }

    private readonly AutoMocker _mocker = new();
    private readonly RsaSecurityKey _key = new(RSA.Create(2048));

    public McpReadRouteRules()
    {
        var keys = _mocker.GetMock<IAsyncInstance<ICollection<SecurityKey>?>>();
        keys.Setup(k => k.GetAsync()).ReturnsAsync(new List<SecurityKey> { _key });
        _mocker.Use<IOptions<Auth0ValidationOptions>>(Options.Create(new Auth0ValidationOptions
        {
            Audience = ApiAudience, Domain = "tenant.example.test", Issuer = Issuer
        }));
        _mocker.Use<IAuth0TokenValidator>(_mocker.CreateInstance<Auth0TokenValidator>());
        _mocker.Use<IClientPrincipalFactory>(_mocker.CreateInstance<ClientPrincipalFactory>());
        _mocker.Use(Options.Create(new HostingOptions { TestMode = false, UserRoles = [] }));
        _mocker.GetMock<IMemoryProbeOrchestrator>()
            .Setup(m => m.Start(It.IsAny<string>())).Returns(Mock.Of<IMemoryProbeScope>());
        _mocker.GetMock<IGetEliminationTermsHandler>()
            .Setup(h => h.Handle(It.IsAny<IHandlerContext>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((IHandlerContext ctx, CancellationToken _) => ctx.Ok());
        _mocker.GetMock<IGetTitleCasingRulesByLanguageHandler>()
            .Setup(h => h.Handle(It.IsAny<IHandlerContext>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((IHandlerContext ctx, string _, CancellationToken _) => ctx.Ok());
    }

    private string Token(string audience, string permissions, string? scope = null, SecurityKey? key = null,
        string issuer = Issuer)
    {
        var claims = permissions.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(p => new Claim("permissions", p)).ToList();
        if (scope != null)
        {
            claims.Add(new Claim("scope", scope));
        }

        // Auth0 issues a person's token for an API with the userinfo audience beside it.
        claims.Add(new Claim("aud", UserInfo));
        var token = new JwtSecurityToken(issuer, audience, claims, DateTime.UtcNow.AddMinutes(-1),
            DateTime.UtcNow.AddMinutes(5), new SigningCredentials(key ?? _key, SecurityAlgorithms.RsaSha256));
        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    private static HttpRequestData Request(string? token, string method = "GET")
    {
        var (request, _) = HttpTestHelpers.CreateRequestResponse(method);
        if (token != null)
        {
            request.Object.Headers.Add("Authorization", "Bearer " + token);
        }

        return request.Object;
    }

    private async Task<HttpStatusCode> Get(Route route, string? token)
    {
        var request = Request(token);
        var response = route == Route.EliminationTerms
            ? await _mocker.CreateInstance<global::Api.Controllers.EliminationTermsController>()
                .Get(request, null!, CancellationToken.None)
            : await _mocker.CreateInstance<global::Api.Controllers.TitleCasingRulesController>()
                .GetByLanguage(request, "en", null!, CancellationToken.None);
        return response.StatusCode;
    }

    [Theory(DisplayName =
        "The two MCP read GETs accept an Api admin as before, an Api token with read:mcp, and an MCP-resource token " +
        "with both use:mcp and admin (Api#455).")]
    [InlineData(Route.EliminationTerms, ApiAudience, "admin", null)]
    [InlineData(Route.TitleCasingRules, ApiAudience, "admin", null)]
    [InlineData(Route.EliminationTerms, ApiAudience, "read:mcp", null)]
    [InlineData(Route.TitleCasingRules, ApiAudience, "read:mcp", null)]
    [InlineData(Route.EliminationTerms, ApiAudience, "", "read:mcp")]
    [InlineData(Route.TitleCasingRules, ApiAudience, "", "read:mcp")]
    [InlineData(Route.EliminationTerms, McpAudience, "use:mcp admin", null)]
    [InlineData(Route.TitleCasingRules, McpAudience, "use:mcp admin", null)]
    public async Task read_gets_allow(Route route, string audience, string permissions, string? scope)
    {
        // Arrange
        var token = Token(audience, permissions, scope);

        // Act
        var status = await Get(route, token);

        // Assert
        status.Should().Be(HttpStatusCode.OK);
    }

    [Theory(DisplayName =
        "The two MCP read GETs refuse an MCP-resource token that lacks use:mcp or admin, an Api token without admin " +
        "or read:mcp, and any other audience.")]
    [InlineData(Route.EliminationTerms, McpAudience, "use:mcp")]
    [InlineData(Route.TitleCasingRules, McpAudience, "use:mcp")]
    [InlineData(Route.EliminationTerms, McpAudience, "admin")]
    [InlineData(Route.TitleCasingRules, McpAudience, "admin")]
    [InlineData(Route.EliminationTerms, McpAudience, "read:mcp")]
    [InlineData(Route.TitleCasingRules, McpAudience, "read:mcp")]
    [InlineData(Route.EliminationTerms, McpAudience, "use:mcp curate")]
    [InlineData(Route.EliminationTerms, ApiAudience, "use:mcp")]
    [InlineData(Route.TitleCasingRules, ApiAudience, "curate")]
    [InlineData(Route.EliminationTerms, "https://other.example.test/", "use:mcp admin read:mcp")]
    [InlineData(Route.TitleCasingRules, "https://other.example.test/mcp", "use:mcp admin")]
    public async Task read_gets_refuse(Route route, string audience, string permissions)
    {
        // Arrange
        var token = Token(audience, permissions);

        // Act
        var status = await Get(route, token);

        // Assert
        status.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Theory(DisplayName = "The MCP read GETs still refuse no token, another signing key and another issuer.")]
    [InlineData("none")]
    [InlineData("key")]
    [InlineData("issuer")]
    public async Task read_gets_refuse_unsigned_callers(string fault)
    {
        // Arrange
        var token = fault switch
        {
            "key" => Token(McpAudience, "use:mcp admin", key: new RsaSecurityKey(RSA.Create(2048))),
            "issuer" => Token(McpAudience, "use:mcp admin", issuer: "https://elsewhere.example.test/"),
            _ => null
        };

        // Act
        var status = await Get(Route.EliminationTerms, token);

        // Assert
        status.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Theory(DisplayName =
        "Every write on those controllers is unchanged: neither an MCP-resource token nor read:mcp can write.")]
    [InlineData(McpAudience, "use:mcp admin")]
    [InlineData(ApiAudience, "read:mcp")]
    public async Task writes_refuse_mcp_callers(string audience, string permissions)
    {
        // Arrange
        var token = Token(audience, permissions);
        var terms = _mocker.CreateInstance<global::Api.Controllers.EliminationTermsController>();
        var rules = _mocker.CreateInstance<global::Api.Controllers.TitleCasingRulesController>();
        var ct = CancellationToken.None;

        // Act
        var responses = new[]
        {
            await terms.Post(Request(token, "POST"), null!,
                new global::Api.Dtos.AddEliminationTermRequest { Term = "bible study" }, ct),
            await terms.Delete(Request(token, "DELETE"), "bible study", null!, ct),
            await rules.PostLowerCaseTerm(Request(token, "POST"), "en", null!,
                new global::Api.Dtos.TitleCasingRulesAddLowerCaseTermRequest { Term = "of" }, ct),
            await rules.DeleteLowerCaseTerm(Request(token, "DELETE"), "en", "of", null!, ct),
            await rules.PutKnownTerm(Request(token, "PUT"), "en", "NXIVM", null!,
                new global::Api.Dtos.KnownTermUpsertBody { Pattern = "nxivm" }, ct),
            await rules.DeleteKnownTerm(Request(token, "DELETE"), "en", "NXIVM", null!, ct),
            await rules.PostIgnoredSubject(Request(token, "POST"), "en", null!,
                new global::Api.Dtos.TitleCasingRulesAddIgnoredSubjectRequest { Term = "cult" }, ct),
            await rules.DeleteIgnoredSubject(Request(token, "DELETE"), "en", "cult", null!, ct)
        };

        // Assert
        responses.Should().OnlyContain(r => r.StatusCode == HttpStatusCode.Unauthorized);
    }

    [Theory(DisplayName =
        "An MCP-resource token is no principal for any other route, because every other route accepts the Api " +
        "audience alone.")]
    [InlineData("use:mcp admin")]
    [InlineData("admin curate")]
    public async Task other_routes_do_not_accept_the_mcp_audience(string permissions)
    {
        // Arrange
        var request = Request(Token(McpAudience, permissions));

        // Act
        var principal = await _mocker.Get<IClientPrincipalFactory>().CreateAsync(request);

        // Assert
        principal.Should().BeNull();
    }
}
