using System.Net;
using System.Text;
using System.Text.Json;
using Api.Services.Proposals;
using AutoFixture;
using FluentAssertions;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.EdgeApi.Configuration;
using RedditPodcastPoster.EdgeApi.Identity;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using Xunit;

namespace FunctionHost.Tests.BusinessRules.AgentProposals;

/// <summary>Reading a claimed proposal from the api Worker (cultpodcasts/Api#603).</summary>
public class ProposalReaderRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private readonly Guid _id;
    private readonly string _token;
    private readonly Uri _endpoint;
    private readonly Dictionary<string, object?> _body;
    private HttpStatusCode _status = HttpStatusCode.OK;
    private HttpRequestMessage? _request;

    public ProposalReaderRules()
    {
        _id = _fixture.Create<Guid>();
        _token = _fixture.Create<string>();
        _endpoint = new Uri($"https://{_fixture.Create<Guid>():N}.test/");
        _body = new Dictionary<string, object?>
        {
            ["id"] = _id,
            ["type"] = "episode",
            ["podcastId"] = _fixture.Create<Guid>(),
            ["episodeId"] = _fixture.Create<Guid>(),
            ["changes"] = new[] { new { field = "ignored", before = false, after = true } },
            ["submitter"] = _fixture.Create<string>(),
            ["supervisors"] = null,
            ["claimedBy"] = _fixture.Create<string>(),
            ["claimedAt"] = _fixture.Create<DateTime>()
        };
        var identity = _mocker.GetMock<IApiWorkerIdentityToken>();
        identity.SetupGet(x => x.IsEnabled).Returns(true);
        identity.Setup(x => x.GetToken(It.IsAny<CancellationToken>())).ReturnsAsync(_token);
        _mocker.Use(Microsoft.Extensions.Options.Options.Create(new ApiOptions { Endpoint = _endpoint }));
        _mocker.Use(new HttpClient(new Handler(request =>
        {
            _request = request;
            return new HttpResponseMessage(_status)
            {
                Content = new StringContent(JsonSerializer.Serialize(_body), Encoding.UTF8, "application/json")
            };
        })));
    }

    [Fact(DisplayName = "The proposal is read from the Worker's private route with the managed identity's token.")]
    public async Task reads_with_the_managed_identity()
    {
        // Arrange
        var claimedBy = (string)_body["claimedBy"]!;

        // Act
        var result = await Read();

        // Assert
        result.Status.Should().Be(ProposalReadStatus.Found);
        result.Proposal!.ClaimedBy.Should().Be(claimedBy);
        result.Proposal.Supervisors.Should().BeNull();
        result.Proposal.Changes.Should().ContainSingle().Which!.Field.Should().Be("ignored");
        _request!.Method.Should().Be(HttpMethod.Get);
        _request.RequestUri.Should().Be(new Uri(_endpoint, $"private/proposals/{_id}"));
        _request.Headers.Authorization!.Parameter.Should().Be(_token);
    }

    [Fact(DisplayName = "With the managed identity off the proposal is unreadable and nothing is sent: there is no " +
                        "Auth0 fallback.")]
    public async Task no_identity_sends_nothing()
    {
        // Arrange
        _mocker.GetMock<IApiWorkerIdentityToken>().SetupGet(x => x.IsEnabled).Returns(false);

        // Act
        var result = await Read();

        // Assert
        result.Status.Should().Be(ProposalReadStatus.Unreadable);
        _request.Should().BeNull();
    }

    [Theory(DisplayName = "Only a 404 means there is no approval in progress; any other failure is unreadable.")]
    [InlineData(HttpStatusCode.NotFound, ProposalReadStatus.NotFound)]
    [InlineData(HttpStatusCode.Unauthorized, ProposalReadStatus.Unreadable)]
    [InlineData(HttpStatusCode.Forbidden, ProposalReadStatus.Unreadable)]
    [InlineData(HttpStatusCode.ServiceUnavailable, ProposalReadStatus.Unreadable)]
    public async Task status_is_mapped(HttpStatusCode status, ProposalReadStatus expected)
    {
        // Arrange
        _status = status;

        // Act
        var result = await Read();

        // Assert
        result.Status.Should().Be(expected);
    }

    [Theory(DisplayName = "A body that is another proposal, or leaves out a member the rules are checked against, is " +
                          "unreadable.")]
    [InlineData("id")]
    [InlineData("supervisors")]
    [InlineData("submitter")]
    [InlineData("claimedBy")]
    public async Task incomplete_or_foreign_body_is_unreadable(string member)
    {
        // Arrange
        if (member == "id")
        {
            _body[member] = _fixture.Create<Guid>();
        }
        else
        {
            _body.Remove(member);
        }

        // Act
        var result = await Read();

        // Assert
        result.Status.Should().Be(ProposalReadStatus.Unreadable);
    }

    [Fact(DisplayName = "A Worker that cannot be reached leaves the proposal unreadable.")]
    public async Task unreachable_worker_is_unreadable()
    {
        // Arrange
        _mocker.Use(new HttpClient(new Handler(_ => throw new HttpRequestException(_fixture.Create<string>()))));

        // Act
        var result = await Read();

        // Assert
        result.Status.Should().Be(ProposalReadStatus.Unreadable);
    }

    private Task<ProposalReadResult> Read() =>
        _mocker.CreateInstance<ProposalReader>().Read(_id, CancellationToken.None);

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken) => Task.FromResult(respond(request));
    }
}
