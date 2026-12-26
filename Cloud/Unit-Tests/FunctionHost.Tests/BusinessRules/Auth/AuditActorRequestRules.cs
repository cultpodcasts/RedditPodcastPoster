using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using Api.Configuration;
using Api.Factories;
using Api.Handlers;
using Api.Handlers.EliminationTerms;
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
using RedditPodcastPoster.Persistence.Abstractions.Auditing;
using Xunit;

namespace FunctionHost.Tests.BusinessRules.Auth;

/// <summary>Real tokens, validator and principal factory: who an Api request writes as (#1937).</summary>
public class AuditActorRequestRules
{
    private const string Audience = "https://api.example.test/";
    private const string Issuer = "https://tenant.example.test/";

    private readonly AutoMocker _mocker = new();
    private readonly RsaSecurityKey _key = new(RSA.Create(2048));
    private readonly AuditActorAccessor _accessor = new("Api");
    private AuditActor? _during;

    public AuditActorRequestRules()
    {
        var keys = _mocker.GetMock<IAsyncInstance<ICollection<SecurityKey>?>>();
        keys.Setup(k => k.GetAsync()).ReturnsAsync(new List<SecurityKey> { _key });
        _mocker.Use<IOptions<Auth0ValidationOptions>>(Options.Create(new Auth0ValidationOptions
        {
            Audience = Audience, Domain = "tenant.example.test", Issuer = Issuer
        }));
        _mocker.Use<IAuth0TokenValidator>(_mocker.CreateInstance<Auth0TokenValidator>());
        _mocker.Use(Options.Create(new HostingOptions { TestMode = false, UserRoles = [] }));
        _mocker.Use<IClientPrincipalFactory>(_mocker.CreateInstance<ClientPrincipalFactory>());
        _mocker.GetMock<IMemoryProbeOrchestrator>()
            .Setup(m => m.Start(It.IsAny<string>())).Returns(Mock.Of<IMemoryProbeScope>());
        _mocker.GetMock<IPostEliminationTermHandler>()
            .Setup(h => h.Handle(It.IsAny<IHandlerContext>(), It.IsAny<global::Api.Dtos.AddEliminationTermRequest>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync((IHandlerContext ctx, global::Api.Dtos.AddEliminationTermRequest _, CancellationToken _) =>
            {
                _during = _accessor.Current;
                return ctx.Ok();
            });
    }

    private async Task Post(params (string Type, string Value)[] claims)
    {
        var token = new JwtSecurityToken(Issuer, Audience,
            claims.Select(x => new Claim(x.Type, x.Value)).Append(new Claim("permissions", "admin")),
            DateTime.UtcNow.AddMinutes(-1), DateTime.UtcNow.AddMinutes(5),
            new SigningCredentials(_key, SecurityAlgorithms.RsaSha256));
        var (request, _) = HttpTestHelpers.CreateRequestResponse("POST");
        request.Object.Headers.Add("Authorization", "Bearer " + new JwtSecurityTokenHandler().WriteToken(token));
        await _mocker.CreateInstance<global::Api.Controllers.EliminationTermsController>().Post(
            request.Object, null!, new global::Api.Dtos.AddEliminationTermRequest { Term = "bible study" },
            CancellationToken.None);
    }

    [Fact(DisplayName =
        "A person's request writes as their token subject alone, though their token names the application too.")]
    public async Task person_is_the_subject()
    {
        // Arrange
        var claims = new[] { ("sub", "auth0|abc123"), ("azp", "website-client") };

        // Act
        await Post(claims);

        // Assert
        _during.Should().Be(AuditActor.Person("auth0|abc123"));
        _accessor.Current.Should().Be(AuditActor.System(AuditTaskNames.ApiInternalJob));
    }

    [Fact(DisplayName = "A machine token writes as a system task carrying its client id, with no subject.")]
    public async Task machine_token_is_a_system_task_with_its_client()
    {
        // Arrange
        var claims = new[]
        {
            ("sub", "Xy12Client@clients"), ("azp", "Xy12Client"), ("gty", "client-credentials")
        };

        // Act
        await Post(claims);

        // Assert
        _during.Should().Be(AuditActor.System(AuditTaskNames.ApiInternalJob, "Xy12Client"));
    }
}
