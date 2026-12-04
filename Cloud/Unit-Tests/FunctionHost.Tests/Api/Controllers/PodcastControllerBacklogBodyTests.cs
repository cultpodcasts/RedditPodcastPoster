using System.Net;
using System.Text;
using System.Text.Json;
using Api.Configuration;
using Api.Controllers;
using Api.Factories;
using Api.Handlers;
using Api.Handlers.Podcasts;
using Api.Models;
using Azure.Diagnostics;
using FluentAssertions;
using Microsoft.Azure.Functions.Worker.Http;
using Microsoft.Extensions.Options;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Auth0.Models;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using Xunit;

namespace FunctionHost.Tests.Api.Controllers;

/// <summary>
/// #1656: <c>POST podcast/index/{name}/backlog</c> takes an optional JSON body. The Isolated worker's <c>[FromBody]</c>
/// conversion throws when <c>Content-Type</c> is absent and on an empty body, and surfaces as HTTP 400 before the
/// controller runs, so the controller reads <c>HttpRequestData.Body</c> itself, only once the caller is authorised.
/// These rules drive the real <see cref="HttpRequestData.Body"/> stream through <see cref="PodcastController.IndexBacklog"/>.
/// </summary>
public class PodcastControllerBacklogBodyTests
{
    private const string ApplicationJson = "application/json";
    private const string JsonBadRequestMessage = "Request body could not be read.";

    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private ClientPrincipal? _principal;

    public PodcastControllerBacklogBodyTests()
    {
        _principal = new ClientPrincipal
        {
            Claims = [new ClientPrincipalClaim { Type = "permissions", Value = "admin" }]
        };
        _mocker.Use(Options.Create(new HostingOptions { TestMode = false, UserRoles = [] }));
        _mocker.GetMock<IClientPrincipalFactory>()
            .Setup(f => f.CreateAsync(It.IsAny<HttpRequestData>()))
            .ReturnsAsync(() => _principal);
        _mocker.GetMock<IMemoryProbeOrchestrator>()
            .Setup(m => m.Start(It.IsAny<string>()))
            .Returns(Mock.Of<IMemoryProbeScope>());
        _mocker.GetMock<IIndexPodcastHandler>()
            .Setup(h => h.HandleBacklog(It.IsAny<IHandlerContext>(), It.IsAny<PodcastBacklogIndexRequest>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync((IHandlerContext ctx, PodcastBacklogIndexRequest _, CancellationToken _) => ctx.Ok());
    }

    public static TheoryData<string?, string?> BodiesThatMeanRequirePreviewFalse() =>
        new()
        {
            { null, null },
            { string.Empty, null },
            { string.Empty, ApplicationJson },
            { " \r\n\t ", null },
            { " \r\n\t ", ApplicationJson },
            { "null", null },
            { "null", ApplicationJson },
            { "{}", null },
            { "{}", ApplicationJson },
            { "{}", "text/plain" },
            { "{\"requirePreview\":false}", null },
            { "{\"requirePreview\":false}", ApplicationJson },
            { "{\"unrelated\":true}", ApplicationJson }
        };

    public static TheoryData<string, string?> BodiesThatRequirePreview() =>
        new()
        {
            { "{\"requirePreview\":true}", null },
            { "{\"requirePreview\":true}", ApplicationJson },
            { "{\"requirePreview\":true}", "text/plain" },
            { "{\"RequirePreview\":true}", null }
        };

    public static TheoryData<string> InvalidBodies() =>
        new()
        {
            "{",
            "not json",
            "{\"requirePreview\":true",
            "[]",
            "[{\"requirePreview\":true}]",
            "\"requirePreview\"",
            "123",
            "true",
            "{\"requirePreview\":\"true\"}",
            "{\"requirePreview\":1}",
            "{\"requirePreview\":null}",
            "{\"requirePreview\":{}}",
            "{\"requirePreview\":[true]}"
        };

    [Theory(DisplayName =
        "When POST backlog index has no body, an empty or whitespace body, JSON null, or an object without requirePreview=true, with any Content-Type or none, the handler is called with RequirePreview=false, because a direct backlog index without a preview must keep working.")]
    [MemberData(nameof(BodiesThatMeanRequirePreviewFalse))]
    public async Task backlog_index_with_an_absent_or_empty_body_requires_no_preview(string? body, string? contentType)
    {
        // Arrange
        var sut = _mocker.CreateInstance<PodcastController>();
        var req = CreateRequest(body, contentType);

        // Act
        var result = await sut.IndexBacklog(req.Object, _fixture.CreateTitle(), CancellationToken.None);

        // Assert
        result.StatusCode.Should().Be(HttpStatusCode.OK);
        VerifyHandlerCalledWith(requirePreview: false);
    }

    [Theory(DisplayName =
        "When POST backlog index carries {\"requirePreview\":true}, with any Content-Type or none, the handler is called with RequirePreview=true, because a confirm of a preview must reject an expired hand-off instead of running a full walk.")]
    [MemberData(nameof(BodiesThatRequirePreview))]
    public async Task backlog_index_with_require_preview_true_forwards_it(string body, string? contentType)
    {
        // Arrange
        var sut = _mocker.CreateInstance<PodcastController>();
        var req = CreateRequest(body, contentType);

        // Act
        var result = await sut.IndexBacklog(req.Object, _fixture.CreateTitle(), CancellationToken.None);

        // Assert
        result.StatusCode.Should().Be(HttpStatusCode.OK);
        VerifyHandlerCalledWith(requirePreview: true);
    }

    [Theory(DisplayName =
        "When POST backlog index carries malformed JSON, a non-object JSON value, or a requirePreview that is not a JSON boolean (including null), it answers HTTP 400 with the input-binding error envelope and never calls the handler, because an ambiguous body must not silently choose whether the slow full walk may run.")]
    [MemberData(nameof(InvalidBodies))]
    public async Task backlog_index_with_an_invalid_body_is_a_bad_request(string body)
    {
        // Arrange
        var sut = _mocker.CreateInstance<PodcastController>();
        var req = CreateRequest(body, ApplicationJson);

        // Act
        var result = await sut.IndexBacklog(req.Object, _fixture.CreateTitle(), CancellationToken.None);

        // Assert
        result.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        ReadErrorMessage(result).Should().Be(JsonBadRequestMessage);
        _mocker.GetMock<IIndexPodcastHandler>().Verify(
            h => h.HandleBacklog(It.IsAny<IHandlerContext>(), It.IsAny<PodcastBacklogIndexRequest>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Theory(DisplayName =
        "When POST backlog index is called without a principal or with a curate-only JWT, it answers 401 without reading the body or calling the handler, because authorisation runs before the body is touched.")]
    [InlineData(null)]
    [InlineData("curate")]
    public async Task backlog_index_that_is_not_authorised_answers_401_without_reading_the_body(string? permission)
    {
        // Arrange
        _principal = permission is null
            ? null
            : new ClientPrincipal
            {
                Claims = [new ClientPrincipalClaim { Type = "permissions", Value = permission }]
            };
        var sut = _mocker.CreateInstance<PodcastController>();
        var bodyStream = new ReadTrackingStream(Encoding.UTF8.GetBytes("{\"requirePreview\":true}"));
        var req = CreateRequest(bodyStream, ApplicationJson);

        // Act
        var result = await sut.IndexBacklog(req.Object, _fixture.CreateTitle(), CancellationToken.None);

        // Assert
        result.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        bodyStream.ReadCount.Should().Be(0);
        _mocker.GetMock<IIndexPodcastHandler>().Verify(
            h => h.HandleBacklog(It.IsAny<IHandlerContext>(), It.IsAny<PodcastBacklogIndexRequest>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact(DisplayName =
        "When POST backlog index is called with an admin JWT and a valid body, the body is read, because the optional body is parsed inside the authorised callback.")]
    public async Task backlog_index_reads_the_body_when_authorised()
    {
        // Arrange
        var sut = _mocker.CreateInstance<PodcastController>();
        var bodyStream = new ReadTrackingStream(Encoding.UTF8.GetBytes("{\"requirePreview\":true}"));
        var req = CreateRequest(bodyStream, ApplicationJson);

        // Act
        var result = await sut.IndexBacklog(req.Object, _fixture.CreateTitle(), CancellationToken.None);

        // Assert
        result.StatusCode.Should().Be(HttpStatusCode.OK);
        bodyStream.ReadCount.Should().BeGreaterThan(0);
        VerifyHandlerCalledWith(requirePreview: true);
    }

    private void VerifyHandlerCalledWith(bool requirePreview) =>
        _mocker.GetMock<IIndexPodcastHandler>().Verify(
            h => h.HandleBacklog(
                It.IsAny<IHandlerContext>(),
                It.Is<PodcastBacklogIndexRequest>(r => r.RequirePreview == requirePreview),
                It.IsAny<CancellationToken>()),
            Times.Once);

    private static Mock<HttpRequestData> CreateRequest(string? body, string? contentType) =>
        CreateRequest(new ReadTrackingStream(Encoding.UTF8.GetBytes(body ?? string.Empty)), contentType);

    private static Mock<HttpRequestData> CreateRequest(Stream body, string? contentType)
    {
        var (req, _) = HttpTestHelpers.CreateRequestResponse("POST");
        var headers = new HttpHeadersCollection();
        if (contentType is not null)
        {
            headers.Add("Content-Type", contentType);
        }

        req.Setup(r => r.Headers).Returns(headers);
        req.Setup(r => r.Body).Returns(body);
        return req;
    }

    private static string? ReadErrorMessage(HttpResponseData response)
    {
        response.Body.Position = 0;
        using var document = JsonDocument.Parse(response.Body);
        return document.RootElement.GetProperty("error").GetString();
    }

    /// <summary>A request body that counts how often the controller reads it.</summary>
    private sealed class ReadTrackingStream(byte[] content) : MemoryStream(content)
    {
        public int ReadCount { get; private set; }

        public override int Read(byte[] buffer, int offset, int count)
        {
            ReadCount++;
            return base.Read(buffer, offset, count);
        }

        public override int Read(Span<byte> buffer)
        {
            ReadCount++;
            return base.Read(buffer);
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            ReadCount++;
            return base.ReadAsync(buffer, offset, count, cancellationToken);
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            ReadCount++;
            return base.ReadAsync(buffer, cancellationToken);
        }
    }
}
