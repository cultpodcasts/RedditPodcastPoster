using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Api.Configuration;
using Api.Factories;
using Api.Handlers;
using Api.Handlers.EliminationTerms;
using Api.Handlers.Films;
using Api.Handlers.News;
using Api.Handlers.TvShows;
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
        TitleCasingRules,
        NewsShow,
        NewsShowSlash,
        Film,
        FilmSlash,
        TvShow,
        TvShowSlash
    }

    private readonly AutoMocker _mocker = new();
    private readonly RsaSecurityKey _key = new(RSA.Create(2048));
    private readonly HostingOptions _hosting = new() { TestMode = false, UserRoles = [] };

    public McpReadRouteRules()
    {
        var keys = _mocker.GetMock<IAsyncInstance<ICollection<SecurityKey>?>>();
        keys.Setup(k => k.GetAsync()).ReturnsAsync(new List<SecurityKey> { _key });
        _mocker.Use<IOptions<Auth0ValidationOptions>>(Options.Create(new Auth0ValidationOptions
        {
            Audience = ApiAudience, Domain = "tenant.example.test", Issuer = Issuer
        }));
        _mocker.Use<IAuth0TokenValidator>(_mocker.CreateInstance<Auth0TokenValidator>());
        _mocker.Use(Options.Create(_hosting));
        _mocker.Use<IClientPrincipalFactory>(_mocker.CreateInstance<ClientPrincipalFactory>());
        _mocker.GetMock<IMemoryProbeOrchestrator>()
            .Setup(m => m.Start(It.IsAny<string>())).Returns(Mock.Of<IMemoryProbeScope>());
        _mocker.GetMock<IGetEliminationTermsHandler>()
            .Setup(h => h.Handle(It.IsAny<IHandlerContext>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((IHandlerContext ctx, CancellationToken _) => ctx.Ok());
        _mocker.GetMock<IGetTitleCasingRulesByLanguageHandler>()
            .Setup(h => h.Handle(It.IsAny<IHandlerContext>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((IHandlerContext ctx, string _, CancellationToken _) => ctx.Ok());
        _mocker.GetMock<IGetNewsShowHandler>()
            .Setup(h => h.Handle(It.IsAny<IHandlerContext>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((IHandlerContext ctx, string _, CancellationToken _) => ctx.Ok());
        _mocker.GetMock<IGetFilmHandler>()
            .Setup(h => h.Handle(It.IsAny<IHandlerContext>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((IHandlerContext ctx, string _, CancellationToken _) => ctx.Ok());
        _mocker.GetMock<IGetTvShowHandler>()
            .Setup(h => h.Handle(It.IsAny<IHandlerContext>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((IHandlerContext ctx, string _, CancellationToken _) => ctx.Ok());
    }

    private string Token(string audience, string permissions, string? scope = null, SecurityKey? key = null,
        string issuer = Issuer, string? secondAudience = null)
    {
        var claims = permissions.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(p => new Claim("permissions", p)).ToList();
        if (scope != null)
        {
            claims.Add(new Claim("scope", scope));
        }

        // Auth0 issues a person's token for an API with the userinfo audience beside it.
        claims.Add(new Claim("aud", UserInfo));
        if (secondAudience != null)
        {
            claims.Add(new Claim("aud", secondAudience));
        }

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

    private Task<HttpStatusCode> Get(Route route, string? token) => Get(route, Request(token));

    private async Task<HttpStatusCode> Get(Route route, HttpRequestData request)
    {
        var ct = CancellationToken.None;
        const string id = "a-name";
        var response = await (route switch
        {
            Route.EliminationTerms => EliminationTerms().Get(request, null!, ct),
            Route.TitleCasingRules => TitleCasingRules().GetByLanguage(request, "en", null!, ct),
            Route.NewsShow => NewsShows().Get(request, id, ct),
            Route.NewsShowSlash => NewsShows().GetSlash(request, id, ct),
            Route.Film => Films().Get(request, id, ct),
            Route.FilmSlash => Films().GetSlash(request, id, ct),
            Route.TvShow => TvShows().Get(request, id, ct),
            _ => TvShows().GetSlash(request, id, ct)
        });
        return response.StatusCode;
    }

    private global::Api.Controllers.EliminationTermsController EliminationTerms() =>
        _mocker.CreateInstance<global::Api.Controllers.EliminationTermsController>();

    private global::Api.Controllers.TitleCasingRulesController TitleCasingRules() =>
        _mocker.CreateInstance<global::Api.Controllers.TitleCasingRulesController>();

    private global::Api.Controllers.NewsShowController NewsShows() =>
        _mocker.CreateInstance<global::Api.Controllers.NewsShowController>();

    private global::Api.Controllers.FilmController Films() =>
        _mocker.CreateInstance<global::Api.Controllers.FilmController>();

    private global::Api.Controllers.TvShowController TvShows() =>
        _mocker.CreateInstance<global::Api.Controllers.TvShowController>();

    [Theory(DisplayName =
        "The news show, film and TV show GETs accept an Api curator as before, an Api token with read:mcp, and an " +
        "MCP-resource token with both use:mcp and admin (#2142).")]
    [MemberData(nameof(CatalogueCallers), true)]
    public async Task catalogue_gets_allow(Route route, string audience, string permissions)
    {
        // Arrange
        var token = Token(audience, permissions);

        // Act
        var status = await Get(route, token);

        // Assert
        status.Should().Be(HttpStatusCode.OK);
    }

    [Theory(DisplayName =
        "The news show, film and TV show GETs refuse an Api token without curate or read:mcp (admin alone, as before), " +
        "an MCP-resource token that lacks use:mcp or admin, and any other audience (#2142).")]
    [MemberData(nameof(CatalogueCallers), false)]
    public async Task catalogue_gets_refuse(Route route, string audience, string permissions)
    {
        // Arrange
        var token = Token(audience, permissions);

        // Act
        var status = await Get(route, token);

        // Assert
        status.Should().Be(HttpStatusCode.Unauthorized);
    }

    public static TheoryData<Route, string, string> CatalogueCallers(bool allowed)
    {
        (string Audience, string Permissions)[] callers = allowed
            ? [(ApiAudience, "curate"), (ApiAudience, "read:mcp"), (McpAudience, "use:mcp admin")]
            :
            [
                (ApiAudience, "admin"), (ApiAudience, "use:mcp"), (McpAudience, "use:mcp"), (McpAudience, "admin"),
                (McpAudience, "read:mcp"), (McpAudience, "use:mcp curate"),
                ("https://other.example.test/mcp", "use:mcp admin")
            ];
        var data = new TheoryData<Route, string, string>();
        foreach (var route in Enum.GetValues<Route>().Where(x => x >= Route.NewsShow))
        {
            foreach (var (audience, permissions) in callers)
            {
                data.Add(route, audience, permissions);
            }
        }

        return data;
    }

    [Theory(DisplayName =
        "Every write on the news show, film and TV show controllers is unchanged: neither an MCP-resource token nor " +
        "read:mcp can write (#2142).")]
    [InlineData(McpAudience, "use:mcp admin")]
    [InlineData(ApiAudience, "read:mcp")]
    public async Task catalogue_writes_refuse_mcp_callers(string audience, string permissions)
    {
        // Arrange
        var token = Token(audience, permissions);
        var id = Guid.NewGuid();
        var ct = CancellationToken.None;

        // Act
        var responses = new[]
        {
            await NewsShows().Patch(Request(token, "PATCH"), id, new global::Api.Dtos.NewsShowChangeRequest(), ct),
            await Films().Patch(Request(token, "PATCH"), id, new global::Api.Dtos.FilmChangeRequest(), ct),
            await Films().Delete(Request(token, "DELETE"), id, ct),
            await TvShows().Patch(Request(token, "PATCH"), id, new global::Api.Dtos.TvShowChangeRequest(), ct)
        };

        // Assert
        responses.Should().OnlyContain(r => r.StatusCode == HttpStatusCode.Unauthorized);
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

    [Theory(DisplayName =
        "A token for both the Api and the MCP audience is held to the MCP rule: use:mcp and admin (Api#455).")]
    [InlineData(Route.EliminationTerms, "admin", HttpStatusCode.Unauthorized)]
    [InlineData(Route.TitleCasingRules, "admin", HttpStatusCode.Unauthorized)]
    [InlineData(Route.EliminationTerms, "read:mcp", HttpStatusCode.Unauthorized)]
    [InlineData(Route.EliminationTerms, "use:mcp admin", HttpStatusCode.OK)]
    [InlineData(Route.TitleCasingRules, "use:mcp admin", HttpStatusCode.OK)]
    public async Task both_audiences_follow_the_mcp_rule(Route route, string permissions, HttpStatusCode expected)
    {
        // Arrange
        var token = Token(ApiAudience, permissions, secondAudience: McpAudience);

        // Act
        var status = await Get(route, token);

        // Assert
        status.Should().Be(expected);
    }

    [Theory(DisplayName =
        "The MCP read GETs read a principal supplied by App Service Authentication only when it is configured on.")]
    [InlineData(Route.EliminationTerms, false, HttpStatusCode.Unauthorized)]
    [InlineData(Route.TitleCasingRules, false, HttpStatusCode.Unauthorized)]
    [InlineData(Route.EliminationTerms, true, HttpStatusCode.OK)]
    [InlineData(Route.TitleCasingRules, true, HttpStatusCode.OK)]
    public async Task supplied_principal_follows_the_setting(Route route, bool enabled, HttpStatusCode expected)
    {
        // Arrange
        _hosting.UseAppServiceAuthentication = enabled;
        var request = Request(null);
        request.Headers.Add("X-MS-CLIENT-PRINCIPAL", Convert.ToBase64String(Encoding.UTF8.GetBytes(
            """{"claims":[{"typ":"permissions","val":"admin"}]}""")));

        // Act
        var status = await Get(route, request);

        // Assert
        status.Should().Be(expected);
    }

    [Theory(DisplayName = "In test mode the MCP read GETs authorise no caller, as the other role-gated routes.")]
    [InlineData(Route.EliminationTerms)]
    [InlineData(Route.TitleCasingRules)]
    public async Task test_mode_authorises_no_caller(Route route)
    {
        // Arrange
        _hosting.TestMode = true;
        var token = Token(ApiAudience, "admin");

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
