using System.Net;
using Api.Configuration;
using Api.Factories;
using FluentAssertions;
using FunctionHost.Tests.Api;
using Microsoft.Azure.Functions.Worker.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Auth0.Models;
using Xunit;

namespace FunctionHost.Tests.BusinessRules.Telemetry;

public class ApiRequestLogVolumeRules
{
    private readonly AutoMocker _mocker = new();

    [Fact(DisplayName =
        "A successful api request writes one Information line, the one with its url and method, because logs are " +
        "not sampled and every line counts against the workspace's daily cap (#2027).")]
    public async Task an_authorised_request_logs_one_information_line()
    {
        // Arrange
        var principal = new ClientPrincipal
        {
            Claims = [new ClientPrincipalClaim { Type = "permissions", Value = "curate" }]
        };
        _mocker.GetMock<IClientPrincipalFactory>()
            .Setup(f => f.CreateAsync(It.IsAny<HttpRequestData>())).ReturnsAsync(principal);
        var logger = new RecordingLogger();
        var sut = new TestFunction(_mocker.Get<IClientPrincipalFactory>(), logger);
        var (request, _) = HttpTestHelpers.CreateRequestResponse("GET");

        // Act
        await sut.Invoke(request.Object);

        // Assert
        logger.Entries.Where(e => e.Level >= LogLevel.Information)
            .Should().ContainSingle().Which.Message.Should().Contain("initiated for");
    }

    private sealed class TestFunction(IClientPrincipalFactory factory, ILogger logger)
        : global::Api.BaseHttpFunction(
            factory, Options.Create(new HostingOptions { TestMode = false, UserRoles = [] }), logger)
    {
        public Task<HttpResponseData> Invoke(HttpRequestData request) =>
            HandleRequest(
                request,
                ["curate"],
                (_, _) => Task.FromResult(request.CreateResponse(HttpStatusCode.Accepted)),
                Unauthorised,
                CancellationToken.None);
    }

    private sealed class RecordingLogger : ILogger
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => Entries.Add((logLevel, formatter(state, exception)));
    }
}
