using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Reflection;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using Api;
using Api.Configuration;
using Api.Dtos.Mapping;
using Api.Factories;
using Api.Handlers.Discovery;
using Api.Handlers.DiscoverySubmissions;
using Api.Handlers.Episodes;
using Api.Models;
using Api.Services.Discovery;
using Api.Services.Episodes;
using Azure.Diagnostics;
using AutoFixture;
using AutoFixture.Kernel;
using FluentAssertions;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Azure.Functions.Worker.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Auth0.Configuration;
using RedditPodcastPoster.Auth0.Validators;
using RedditPodcastPoster.DependencyInjection;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.ContentKinds;
using RedditPodcastPoster.Models.Discovery;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.Subjects.Providers;
using RedditPodcastPoster.Text.Sanitisers;
using RedditPodcastPoster.UrlSubmission.Staging;
using Xunit;

namespace FunctionHost.Tests.Api.Controllers;

/// <summary>
/// #2224: what a supervised curator's MCP sign-in reaches. Real signed tokens go through the real validator and
/// principal factory, and the routes are found by reflection, so a route added later is covered too.
/// </summary>
public class DiscoveryMcpSignInRules
{
    private const string UseMcp = "use:mcp";
    private const string Curate = "curate";
    private const string Supervised = "curate:supervised";

    /// <summary>The functions an MCP-resource token may reach beyond the MCP read routes.</summary>
    private static readonly string[] SupervisedDiscoveryFunctions =
    [
        "DiscoveryCurationGet", "DiscoveryCurationPost", "DiscoverySubmissionsGet", "DiscoverySubmissionGet",
        "PodcastNameEpisodeGet", "PodcastNameEpisodeGetSlash"
    ];

    /// <summary>Takes any caller, with or without a token.</summary>
    private const string AnonymousFunction = "Test";

    private static readonly RsaSecurityKey Key = new(RSA.Create(2048));

    private readonly Fixture _fixture = new();
    private readonly string _audience;
    private readonly string _issuer;

    public DiscoveryMcpSignInRules()
    {
        _audience = $"https://{_fixture.Create<Guid>():N}.test";
        _issuer = $"https://{_fixture.Create<Guid>():N}.test/";
        _fixture.Register(() => JsonSerializer.SerializeToElement(new { }));
    }

    [Fact(DisplayName =
        "Only the discovery and episode controllers are built on the base that takes a supervised curator's MCP sign-in; the " +
        "shared bases of every other function do not have it (#2224).")]
    public void only_the_discovery_and_episode_controllers_can_take_the_sign_in()
    {
        // Arrange
        var functions = typeof(BaseHttpFunction).Assembly.GetTypes().Where(x => !x.IsAbstract);

        // Act
        var taking = functions.Where(x => x.IsAssignableTo(typeof(SupervisedDiscoveryHttpFunction))).ToArray();

        // Assert
        taking.Should().BeEquivalentTo(
        [
            typeof(global::Api.Controllers.DiscoveryCurationController),
            typeof(global::Api.Controllers.DiscoverySubmissionsController),
            typeof(global::Api.Controllers.EpisodeController)
        ]);
    }

    [Fact(DisplayName = "A supervised curator's MCP sign-in (use:mcp, curate, curate:supervised) reaches the " +
                        "discovery room, the own-submissions reads, the supervised submit and the episode read, and " +
                        "no other route.")]
    public async Task supervised_mcp_token_reaches_only_discovery()
    {
        // Arrange
        var token = McpToken(UseMcp, Curate, Supervised);

        // Act
        var reached = await Reached(token);

        // Assert
        reached.Should().BeEquivalentTo(SupervisedDiscoveryFunctions.Append(AnonymousFunction));
    }

    [Theory(DisplayName = "An MCP sign-in missing use:mcp, curate or curate:supervised reaches no route, plain " +
                          "curate included.")]
    [InlineData(Curate, Supervised)]
    [InlineData(UseMcp, Supervised)]
    [InlineData(UseMcp, Curate)]
    [InlineData(UseMcp)]
    public async Task mcp_token_missing_a_permission_reaches_nothing(params string[] permissions)
    {
        // Arrange
        var token = McpToken(permissions);

        // Act
        var reached = await Reached(token);

        // Assert
        reached.Should().Equal(AnonymousFunction);
    }

    [Theory(DisplayName =
        "The supervised MCP sign-in is for a person: a machine (client-credentials) token for the MCP resource " +
        "reaches no route, even with every supervised discovery permission (#2242).")]
    [InlineData(true, "")]
    [InlineData(false, "@clients")]
    public async Task machine_mcp_token_reaches_nothing(bool grantType, string subjectSuffix)
    {
        // Arrange
        var token = TokenFor(_fixture.Create<string>() + subjectSuffix, McpAudience, grantType,
            UseMcp, Curate, Supervised);

        // Act
        var reached = await Reached(token);

        // Assert
        reached.Should().Equal(AnonymousFunction);
    }

    [Theory(DisplayName = "An MCP sign-in that also carries supervise or admin reaches no route, even with every " +
                          "supervised discovery permission.")]
    [InlineData("supervise")]
    [InlineData("admin")]
    public async Task mcp_token_with_supervisor_rights_is_refused_on_discovery(string extra)
    {
        // Arrange
        var token = McpToken(UseMcp, Curate, Supervised, extra);

        // Act
        var reached = await Reached(token, only: SupervisedDiscoveryFunctions);

        // Assert
        reached.Should().BeEmpty();
    }

    [Fact(DisplayName = "An MCP sign-in gets no permission from hosting:UserRoles.")]
    public async Task mcp_token_is_not_topped_up()
    {
        // Arrange
        var token = McpToken(UseMcp);
        var hosting = new HostingOptions { UserRoles = [Curate, Supervised] };

        // Act
        var reached = await Reached(token, hosting, SupervisedDiscoveryFunctions);

        // Assert
        reached.Should().BeEmpty();
    }

    [Fact(DisplayName = "An admin's MCP sign-in is refused on the discovery routes as before.")]
    public async Task admin_mcp_token_is_refused_on_discovery()
    {
        // Arrange
        var token = McpToken(UseMcp, "admin");

        // Act
        var reached = await Reached(token, only: SupervisedDiscoveryFunctions);

        // Assert
        reached.Should().BeEmpty();
    }

    [Theory(DisplayName = "Api-audience callers reach the discovery routes as before: a curator's web sign-in, an " +
                          "admin and a supervised machine client.")]
    [InlineData(false, new[] { Curate }, new[]
        { "DiscoveryCurationGet", "DiscoveryCurationPost", "PodcastNameEpisodeGet", "PodcastNameEpisodeGetSlash" })]
    [InlineData(false, new[] { "admin", Curate }, new[]
    {
        "DiscoveryCurationGet", "DiscoveryCurationPost", "DiscoverySubmissionsGet", "DiscoverySubmissionGet",
        "PodcastNameEpisodeGet", "PodcastNameEpisodeGetSlash"
    })]
    [InlineData(true, new[] { Curate, Supervised }, new[]
    {
        "DiscoveryCurationGet", "DiscoveryCurationPost", "DiscoverySubmissionsGet", "DiscoverySubmissionGet",
        "PodcastNameEpisodeGet", "PodcastNameEpisodeGetSlash"
    })]
    public async Task api_audience_callers_are_unchanged(bool machine, string[] permissions, string[] expected)
    {
        // Arrange
        var token = Token(_audience, machine, permissions);

        // Act
        var reached = await Reached(token, only: SupervisedDiscoveryFunctions);

        // Assert
        reached.Should().BeEquivalentTo(expected);
    }

    [Fact(DisplayName = "Over MCP one submission is shown only to its own submitter.")]
    public async Task another_curators_submission_is_refused()
    {
        // Arrange
        var subject = _fixture.Create<string>();
        var theirs = _fixture.Build<DiscoverySubmission>()
            .With(x => x.SubmitterSubject, _fixture.Create<string>())
            .With(x => x.Status, DiscoverySubmissionStatus.Pending)
            .Create();
        var (controller, mocker) = SubmissionsWithRealHandlers();
        mocker.GetMock<IDiscoverySubmissionsRepository>()
            .Setup(x => x.GetById(theirs.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(theirs);
        var request = Request(TokenFor(subject, McpAudience, false, UseMcp, Curate, Supervised));

        // Act
        var response = await controller.Get(request, theirs.Id, null!, CancellationToken.None);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        mocker.GetMock<IDiscoveryResultsService>().VerifyNoOtherCalls();
    }

    [Fact(DisplayName = "Over MCP the submissions list is the caller's own, never the supervisor queue.")]
    public async Task list_is_own_submissions()
    {
        // Arrange
        var subject = _fixture.Create<string>();
        var (controller, mocker) = SubmissionsWithRealHandlers();
        var repository = mocker.GetMock<IDiscoverySubmissionsRepository>();
        repository.Setup(x => x.GetBySubmitter(subject, It.IsAny<CancellationToken>()))
            .Returns(AsyncEnumerable.Empty<DiscoverySubmission>());
        var request = Request(TokenFor(subject, McpAudience, false, UseMcp, Curate, Supervised));

        // Act
        var response = await controller.List(request, null!, CancellationToken.None);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        repository.Verify(x => x.GetBySubmitter(subject, It.IsAny<CancellationToken>()), Times.Once);
        repository.VerifyNoOtherCalls();
    }

    [Theory(DisplayName =
        "A supervised submit from an MCP sign-in can carry at most 50 reports; a larger one is refused and nothing " +
        "is held. Api-audience callers have no cap (#2241).")]
    [InlineData(true, 50, HttpStatusCode.Accepted)]
    [InlineData(true, 51, HttpStatusCode.BadRequest)]
    [InlineData(false, 51, HttpStatusCode.Accepted)]
    public async Task mcp_submit_is_capped(bool mcp, int reports, HttpStatusCode expected)
    {
        // Arrange
        var token = mcp
            ? McpToken(UseMcp, Curate, Supervised)
            : Token(_audience, true, Curate, Supervised);
        var mocker = Mocker(new HostingOptions { UserRoles = [] });
        // Off, so a supervised submit is held; with staging on it is staged instead (#2253).
        mocker.Use(Options.Create(new SubmitStagingOptions()));
        var hold = mocker.GetMock<IDiscoverySubmissionHoldService>();
        hold.Setup(x => x.HoldAsync(It.IsAny<DiscoverySubmitRequest>(), It.IsAny<string>(),
                It.IsAny<IReadOnlyList<string>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DiscoverySubmissionHoldResult(DiscoverySubmissionHoldStatus.Held, Guid.NewGuid()));
        mocker.Use<IPostDiscoveryCurationHandler>(mocker.CreateInstance<PostDiscoveryCurationHandler>());
        var controller = mocker.CreateInstance<global::Api.Controllers.DiscoveryCurationController>();
        var body = new global::Api.Dtos.DiscoverySubmitRequest
        {
            DiscoveryResultsDocumentIds = Enumerable.Range(0, reports).Select(_ => Guid.NewGuid()).ToArray()
        };

        // Act
        var response = await controller.Post(Request(token), null!, body, CancellationToken.None);

        // Assert
        response.StatusCode.Should().Be(expected);
        hold.Verify(x => x.HoldAsync(It.IsAny<DiscoverySubmitRequest>(), It.IsAny<string>(),
                It.IsAny<IReadOnlyList<string>>(), It.IsAny<CancellationToken>()),
            expected == HttpStatusCode.Accepted ? Times.Once() : Times.Never());
    }

    [Theory(DisplayName =
        "The episode read answers a supervised curator's MCP sign-in with the proposable fields only; an " +
        "Api-audience curator gets the full episode as before (cultpodcasts/Api#569).")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task episode_read_answers_the_edit_fields_over_mcp(bool mcp)
    {
        // Arrange
        var domain = new DomainTestFixture();
        var podcast = domain.CreatePodcast();
        var episode = domain.CreateStoredEpisode(podcast);
        var mocker = Mocker(new HostingOptions { UserRoles = [] });
        mocker.GetMock<IEpisodeGetService>()
            .Setup(x => x.GetAsync(It.IsAny<PodcastEpisodeRequestWrapper>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new EpisodeGetResult(EpisodeGetStatus.Ok, episode, podcast, [],
                new PlayableKind(ContentKind.Episode, podcast.Id, podcast.Name, _fixture.Create<string>(),
                    _fixture.Create<string>())));
        mocker.Use(new EpisodeDtoMapper(Mock.Of<ITextSanitiser>(), Mock.Of<IPlayableGuestDtoEnricher>(),
            Mock.Of<ICachedSubjectProvider>()));
        mocker.Use<IGetEpisodeHandler>(mocker.CreateInstance<GetEpisodeHandler>());
        var controller = mocker.CreateInstance<global::Api.Controllers.EpisodeController>();
        var token = mcp ? McpToken(UseMcp, Curate, Supervised) : Token(_audience, false, Curate);

        // Act
        var response = await controller.GetByPodcastIdentifier(
            Request(token), podcast.Id.ToString(), episode.Id, null!, CancellationToken.None);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Body.Position = 0;
        using var body = await JsonDocument.ParseAsync(response.Body);
        var names = body.RootElement.EnumerateObject().Select(x => x.Name);
        if (mcp)
        {
            names.Should().BeEquivalentTo(
                "id", "podcastId", "podcastName", "contentKind", "title", "description", "subjects", "searchTerms",
                "ignored", "removed");
        }
        else
        {
            names.Should().Contain(["tweeted", "urls", "displayTitle", "displayDescription"]);
        }
    }

    private string McpAudience => _audience + "/mcp";

    private string McpToken(params string[] permissions) => Token(McpAudience, false, permissions);

    private string Token(string audience, bool machine, params string[] permissions) =>
        TokenFor(_fixture.Create<string>(), audience, machine, permissions);

    private string TokenFor(string subject, string audience, bool machine, params string[] permissions)
    {
        var claims = permissions.Select(x => new Claim("permissions", x)).Append(new Claim("sub", subject));
        if (machine)
        {
            claims = claims.Append(new Claim("gty", "client-credentials"));
        }

        var now = DateTime.UtcNow;
        return new JwtSecurityTokenHandler().WriteToken(new JwtSecurityToken(_issuer, audience, claims,
            now.AddMinutes(-1), now.AddMinutes(10), new SigningCredentials(Key, SecurityAlgorithms.RsaSha256)));
    }

    private ClientPrincipalFactory Factory(HostingOptions hosting)
    {
        var keys = new AutoMocker().GetMock<IAsyncInstance<ICollection<SecurityKey>?>>();
        keys.Setup(x => x.GetAsync()).ReturnsAsync([Key]);
        var validator = new Auth0TokenValidator(keys.Object,
            Options.Create(new Auth0ValidationOptions { Audience = _audience, Issuer = _issuer, Domain = _issuer }),
            NullLogger<Auth0TokenValidator>.Instance);
        return new ClientPrincipalFactory(validator, Options.Create(hosting),
            NullLogger<ClientPrincipalFactory>.Instance);
    }

    private AutoMocker Mocker(HostingOptions hosting)
    {
        var mocker = new AutoMocker();
        mocker.Use(Options.Create(hosting));
        // On, so the staged-submission routes are reached rather than answering 404 before any sign-in check.
        mocker.Use(Options.Create(new SubmitStagingOptions { Enabled = true }));
        mocker.Use<IClientPrincipalFactory>(Factory(hosting));
        mocker.GetMock<IMemoryProbeOrchestrator>()
            .Setup(x => x.Start(It.IsAny<string>()))
            .Returns(Mock.Of<IMemoryProbeScope>());
        return mocker;
    }

    private (global::Api.Controllers.DiscoverySubmissionsController, AutoMocker) SubmissionsWithRealHandlers()
    {
        var mocker = Mocker(new HostingOptions { UserRoles = [] });
        mocker.Use(TimeProvider.System);
        var service = mocker.CreateInstance<DiscoverySubmissionReviewService>();
        mocker.Use<IGetDiscoverySubmissionsHandler>(new GetDiscoverySubmissionsHandler(service));
        mocker.Use<IGetDiscoverySubmissionHandler>(new GetDiscoverySubmissionHandler(service));
        return (mocker.CreateInstance<global::Api.Controllers.DiscoverySubmissionsController>(), mocker);
    }

    private static HttpRequestData Request(string token)
    {
        var (request, _) = HttpTestHelpers.CreateRequestResponse("GET");
        var headers = new HttpHeadersCollection();
        headers.Add("Authorization", $"Bearer {token}");
        request.Setup(x => x.Headers).Returns(headers);
        request.Setup(x => x.Query).Returns([]);
        return request.Object;
    }

    /// <summary>The HTTP functions that did not answer 401 to <paramref name="token"/>.</summary>
    private async Task<string[]> Reached(string token, HostingOptions? hosting = null, string[]? only = null)
    {
        hosting ??= new HostingOptions { UserRoles = [] };
        var routes = typeof(BaseHttpFunction).Assembly.GetTypes()
            .SelectMany(type => type.GetMethods(BindingFlags.Public | BindingFlags.Instance))
            .Where(method => method.GetParameters()
                .Any(x => x.GetCustomAttribute<HttpTriggerAttribute>() != null))
            .Select(method => (Method: method, Name: method.GetCustomAttribute<FunctionAttribute>()!.Name))
            .Where(route => only == null || only.Contains(route.Name))
            .ToArray();
        routes.Should().HaveCountGreaterThanOrEqualTo(only?.Length ?? 100, "the routes must have been found");

        var reached = new List<string>();
        foreach (var (method, name) in routes)
        {
            var controller = Mocker(hosting).CreateInstance(method.ReflectedType!);
            var arguments = method.GetParameters().Select(x => Argument(x.ParameterType, token)).ToArray();
            var response = await (Task<HttpResponseData>)method.Invoke(controller, arguments)!;
            if (response?.StatusCode != HttpStatusCode.Unauthorized)
            {
                reached.Add(name);
            }
        }

        return reached.ToArray();
    }

    private object? Argument(Type type, string token)
    {
        if (type == typeof(HttpRequestData))
        {
            return Request(token);
        }

        if (type == typeof(CancellationToken))
        {
            return CancellationToken.None;
        }

        // Catch-all routes answer 404 to a path without a trailing id before looking at the caller.
        if (type == typeof(string))
        {
            return $"{_fixture.Create<Guid>():N}/{_fixture.Create<Guid>()}";
        }

        return type == typeof(FunctionContext) ? null : new SpecimenContext(_fixture).Resolve(type);
    }
}
