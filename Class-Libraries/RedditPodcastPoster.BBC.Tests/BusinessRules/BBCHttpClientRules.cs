using System.Net;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using RedditPodcastPoster.BBC.Clients;
using RedditPodcastPoster.Episodes.TestSupport;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;

namespace RedditPodcastPoster.BBC.Tests.BusinessRules;

public class BBCHttpClientRules
{
    private readonly DomainTestFixture _fixture = new();

    [Fact(DisplayName =
        "When GetAllowingNotFoundAsync receives HTTP 404, the BBC HTTP client does not log Error, because an " +
        "optional feed miss is expected and the caller owns the skip Warning.")]
    public async Task allowing_not_found_get_does_not_log_error_on_404()
    {
        // Arrange
        var url = CreateFeedUri();
        var logger = new RecordingLogger<BBCHttpClient>();
        using var httpClient = new HttpClient(new StubHttpMessageHandler(HttpStatusCode.NotFound));
        var sut = new BBCHttpClient(httpClient, logger);

        // Act
        using var response = await sut.GetAllowingNotFoundAsync(url);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        logger.Entries.Should().NotContain(entry => entry.Level >= LogLevel.Error);
    }

    [Fact(DisplayName =
        "When GetAsync receives HTTP 404, the BBC HTTP client logs Error, because that path is for required pages " +
        "and only GetAllowingNotFoundAsync treats 404 as an expected miss.")]
    public async Task get_async_logs_error_on_404()
    {
        // Arrange
        var url = CreateFeedUri();
        var logger = new RecordingLogger<BBCHttpClient>();
        using var httpClient = new HttpClient(new StubHttpMessageHandler(HttpStatusCode.NotFound));
        var sut = new BBCHttpClient(httpClient, logger);

        // Act
        using var response = await sut.GetAsync(url);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        logger.Entries.Should().Contain(entry => entry.Level == LogLevel.Error);
    }

    private Uri CreateFeedUri()
    {
        var pid = CreateBbcProgrammePid();
        return new Uri($"https://podcasts.files.bbci.co.uk/{pid}.rss");
    }

    private string CreateBbcProgrammePid()
    {
        const string alphabet = "abcdefghijklmnopqrstuvwxyz0123456789";
        var chars = new char[7];
        for (var i = 0; i < chars.Length; i++)
        {
            chars[i] = alphabet[Math.Abs(_fixture.Create<int>()) % alphabet.Length];
        }

        return "m" + new string(chars);
    }

    private sealed class StubHttpMessageHandler(HttpStatusCode status) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(status));
    }
}