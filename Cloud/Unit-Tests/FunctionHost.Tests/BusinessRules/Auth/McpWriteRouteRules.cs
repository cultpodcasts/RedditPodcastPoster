using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Security.Claims;
using System.Security.Cryptography;
using Api.Configuration;
using Api.Controllers;
using Api.Dtos;
using Api.Factories;
using Api.Handlers;
using Api.Handlers.News;
using Api.Models;
using Azure.Diagnostics;
using FluentAssertions;
using FunctionHost.Tests.Api;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Auth0.Configuration;
using RedditPodcastPoster.Auth0.Validators;
using RedditPodcastPoster.DependencyInjection;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Persistence.Abstractions.Auditing;
using Xunit;

namespace FunctionHost.Tests.BusinessRules.Auth;

/// <summary>Real tokens, validator and principal factory: who may clear the show from news reports (#2200).</summary>
public class McpWriteRouteRules
{
    private const string Audience = "https://api.example.test/";
    private const string Issuer = "https://tenant.example.test/";

    private readonly AutoMocker _mocker = new();
    private readonly DomainTestFixture _fixture = new();
    private readonly RsaSecurityKey _key = new(RSA.Create(2048));
    private readonly AuditActorAccessor _accessor = new("Api");
    private readonly McpWriteOptions _options = new();
    private readonly Mock<IMemoryProbeScope> _probe = new();
    private bool _handlerFails;
    private readonly string _proof;
    private readonly string _client;
    private AuditActor? _during;

    public McpWriteRouteRules()
    {
        _proof = _fixture.CreateGuid().ToString("N");
        _client = _fixture.CreateYouTubeId();
        _options.Proof = _proof;
        var keys = _mocker.GetMock<IAsyncInstance<ICollection<SecurityKey>?>>();
        keys.Setup(k => k.GetAsync()).ReturnsAsync(new List<SecurityKey> { _key });
        _mocker.Use<IOptions<Auth0ValidationOptions>>(Options.Create(new Auth0ValidationOptions
        {
            Audience = Audience, Domain = "tenant.example.test", Issuer = Issuer
        }));
        _mocker.Use<IAuth0TokenValidator>(_mocker.CreateInstance<Auth0TokenValidator>());
        _mocker.Use(Options.Create(new HostingOptions { TestMode = false, UserRoles = [] }));
        _mocker.Use(Options.Create(_options));
        _mocker.Use<IClientPrincipalFactory>(_mocker.CreateInstance<ClientPrincipalFactory>());
        _mocker.GetMock<IMemoryProbeOrchestrator>()
            .Setup(m => m.Start(It.IsAny<string>())).Returns(_probe.Object);
        _mocker.GetMock<IPostNewsReportNewsShowMoveHandler>()
            .Setup(h => h.Handle(It.IsAny<IHandlerContext>(), It.IsAny<NewsReportNewsShowMoveCommand>(),
                It.IsAny<CancellationToken>()))
            .Returns((IHandlerContext ctx, NewsReportNewsShowMoveCommand _, CancellationToken token) =>
            {
                _during = _accessor.Current;
                if (_handlerFails)
                {
                    throw new InvalidOperationException();
                }

                return ctx.Accepted(new { }, token);
            });
    }

    private async Task<HttpStatusCode> Send(
        string permission, string? proof, string? auditId = null, bool move = false, bool machine = true)
    {
        var claims = new List<Claim>
        {
            new("sub", machine ? $"{_client}@clients" : $"auth0|{_client}"),
            new("azp", _client),
            new("permissions", permission)
        };
        var token = new JwtSecurityToken(Issuer, Audience, claims,
            DateTime.UtcNow.AddMinutes(-1), DateTime.UtcNow.AddMinutes(5),
            new SigningCredentials(_key, SecurityAlgorithms.RsaSha256));
        var (request, _) = HttpTestHelpers.CreateRequestResponse("POST");
        request.Object.Headers.Add("Authorization", "Bearer " + new JwtSecurityTokenHandler().WriteToken(token));
        if (proof is not null)
        {
            request.Object.Headers.Add(McpWriteRequest.ProofHeader, proof);
        }

        if (auditId is not null)
        {
            request.Object.Headers.Add(McpWriteRequest.AuditIdHeader, auditId);
        }

        var body = new NewsReportNewsShowMoveRequest { ReportIds = [_fixture.CreateGuid()] };
        var sut = _mocker.CreateInstance<NewsShowController>();
        var response = move
            ? await sut.MoveReports(request.Object, _fixture.CreateGuid(), body, CancellationToken.None)
            : await sut.ClearReports(request.Object, body, CancellationToken.None);
        return response.StatusCode;
    }

    [Fact(DisplayName =
        "write:mcp with the Worker's proof clears, answering 202, and writes as the agent task with its client and audit id.")]
    public async Task proven_agent_write_is_accepted()
    {
        // Arrange
        var auditId = _fixture.CreateGuid().ToString();

        // Act
        var status = await Send("write:mcp", _proof, auditId);

        // Assert
        status.Should().Be(HttpStatusCode.Accepted);
        _during.Should().Be(AuditActor.System(AuditTaskNames.McpCuratorData, _client, auditId));
    }

    [Theory(DisplayName = "write:mcp is refused when the proof is missing or wrong.")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task missing_or_wrong_proof_is_refused(bool wrong)
    {
        // Arrange
        var sent = wrong ? _proof[..^1] : null;

        // Act
        var status = await Send("write:mcp", sent);

        // Assert
        status.Should().Be(HttpStatusCode.Unauthorized);
        _during.Should().BeNull();
    }

    [Theory(DisplayName = "An unset, empty or off setting refuses every agent write, whatever is sent.")]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("off")]
    public async Task unset_setting_refuses(string? setting)
    {
        // Arrange
        _options.Proof = setting;

        // Act
        var status = await Send("write:mcp", setting);

        // Assert
        status.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact(DisplayName = "The proof alone, without write:mcp, is refused.")]
    public async Task proof_without_permission_is_refused()
    {
        // Arrange
        const string permission = "read:mcp";

        // Act
        var status = await Send(permission, _proof);

        // Assert
        status.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact(DisplayName = "A curator needs no proof, and an audit id they send is not kept.")]
    public async Task curator_is_unaffected()
    {
        // Arrange
        var auditId = _fixture.CreateGuid().ToString();

        // Act
        var status = await Send("curate", null, auditId, machine: false);

        // Assert
        status.Should().Be(HttpStatusCode.Accepted);
        _during.Should().Be(AuditActor.Person($"auth0|{_client}"));
    }

    [Theory(DisplayName =
        "A failing clear answers 500 and ends the memory probe as failed, for a curator and for an agent.")]
    [InlineData("curate")]
    [InlineData("write:mcp")]
    public async Task failure_is_probed_and_answered(string permission)
    {
        // Arrange
        _handlerFails = true;

        // Act
        var status = await Send(permission, _proof);

        // Assert
        status.Should().Be(HttpStatusCode.InternalServerError);
        _probe.Verify(x => x.End(false, nameof(InvalidOperationException)), Times.Once);
    }

    [Fact(DisplayName = "No other write accepts write:mcp, even with the proof.")]
    public async Task other_writes_refuse_the_agent()
    {
        // Arrange
        const string permission = "write:mcp";

        // Act
        var status = await Send(permission, _proof, move: true);

        // Assert
        status.Should().Be(HttpStatusCode.Unauthorized);
    }
}
