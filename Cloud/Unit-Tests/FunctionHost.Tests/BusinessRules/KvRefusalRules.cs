using RedditPodcastPoster.Cloudflare.Models;
using System.Net;
using System.Text;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Cloudflare.Clients;
using RedditPodcastPoster.Cloudflare.Configuration;
using RedditPodcastPoster.CloudflareRedirect.Configuration;
using RedditPodcastPoster.CloudflareRedirect.Models;
using RedditPodcastPoster.CloudflareRedirect.Services;
using Xunit;

namespace FunctionHost.Tests.BusinessRules;

/// <summary>#2193: Cloudflare KV can refuse a read with 403 and an HTML page.</summary>
public class KvRefusalRules
{
    private readonly AutoMocker _mocker = new();
    private readonly string _namespace = Guid.NewGuid().ToString("N");
    private readonly string _key = Guid.NewGuid().ToString("N");
    private readonly string _page = $"<!DOCTYPE html>{new string('x', 5000)}";

    private sealed class Handler(Func<HttpRequestMessage, (HttpStatusCode Status, string Body)> answer)
        : HttpMessageHandler
    {
        public List<HttpMethod> Methods { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Methods.Add(request.Method);
            var (status, body) = answer(request);
            return Task.FromResult(new HttpResponseMessage(status)
            {
                Content = new StringContent(body, Encoding.UTF8)
            });
        }
    }

    private KVClient Client(Handler handler) => new(
        new HttpClient(handler),
        Options.Create(new CloudFlareOptions { AccountId = _namespace, KVApiToken = _key, R2AccessKey = _key, R2SecretKey = _key }),
        _mocker.Get<ILogger<KVClient>>());

    private Handler Refused() => new(_ => (HttpStatusCode.Forbidden, _page));

    private string Logged() => string.Join(
        "\n",
        _mocker.GetMock<ILogger<KVClient>>().Invocations
            .Where(x => x.Method.Name == nameof(ILogger.Log) && LogLevel.Error.Equals(x.Arguments[0]))
            .Select(x => $"{x.Arguments[2]}"));

    [Fact(DisplayName = "A refused key listing fails with the status, and its HTML page is not parsed.")]
    public async Task refused_listing_fails_with_status()
    {
        // Arrange
        var client = Client(Refused());

        // Act
        var act = () => client.GetAll(_namespace);

        // Assert
        var thrown = await act.Should().ThrowAsync<HttpRequestException>();
        thrown.Which.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        thrown.Which.Message.Should().Contain("403").And.NotContain("<!DOCTYPE");
    }

    [Fact(DisplayName = "A refused value read fails; the refusal page is never returned as the value.")]
    public async Task refused_read_fails()
    {
        // Arrange
        var client = Client(Refused());

        // Act
        var act = () => client.Read(_key, _namespace);

        // Assert
        (await act.Should().ThrowAsync<HttpRequestException>()).Which.StatusCode
            .Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact(DisplayName = "A key that does not exist reads as no value.")]
    public async Task missing_key_reads_as_nothing()
    {
        // Arrange
        var client = Client(new Handler(_ => (HttpStatusCode.NotFound, "{\"success\":false}")));

        // Act
        var value = await client.Read(_key, _namespace);

        // Assert
        value.Should().BeNull();
    }

    [Theory(DisplayName = "A refusal is logged as the operation that was refused, with a shortened response body.")]
    [InlineData(true, "list-keys")]
    [InlineData(false, "read-value")]
    public async Task log_names_the_operation(bool listing, string operation)
    {
        // Arrange
        var client = Client(Refused());
        Func<Task> act = listing ? () => client.GetAll(_namespace) : () => client.Read(_key, _namespace);

        // Act
        await act.Should().ThrowAsync<HttpRequestException>();

        // Assert
        var logged = Logged();
        logged.Should().Contain(operation).And.NotContain("write");
        logged.Length.Should().BeLessThan(1000);
    }

    [Fact(DisplayName = "A refused listing is not an empty redirect list: the loop guard fails and nothing is written.")]
    public async Task refused_listing_writes_no_redirect()
    {
        // Arrange
        var handler = Refused();
        _mocker.Use<IKVClient>(Client(handler));
        _mocker.Use(Options.Create(new RedirectOptions { KVRedirectNamespaceId = _namespace }));
        var service = _mocker.CreateInstance<RedirectService>();

        // Act
        var act = () => service.CreatePodcastRedirect(new PodcastRedirect(_key, _namespace));

        // Assert
        await act.Should().ThrowAsync<HttpRequestException>();
        handler.Methods.Should().Equal(HttpMethod.Get);
    }

    [Fact(DisplayName = "A podcast redirect that KV does not store fails; it is not reported as written (#2206).")]
    public async Task refused_redirect_write_fails()
    {
        // Arrange
        var client = _mocker.GetMock<IKVClient>();
        client.Setup(x => x.GetAll(_namespace)).ReturnsAsync(new Dictionary<string, string>());
        client.Setup(x => x.Write(It.IsAny<KVRecord>(), _namespace)).ReturnsAsync(new WriteResult(false));
        _mocker.Use(Options.Create(new RedirectOptions { KVRedirectNamespaceId = _namespace }));
        var service = _mocker.CreateInstance<RedirectService>();

        // Act
        var act = () => service.CreatePodcastRedirect(new PodcastRedirect(_key, _namespace));

        // Assert
        await act.Should().ThrowAsync<InvalidOperationException>();
    }

    [Theory(DisplayName =
        "An undone merge removes a podcast redirect only while it still points at that merge's target (#2181).")]
    [InlineData(true, 1)]
    [InlineData(false, 0)]
    public async Task redirect_is_removed_only_while_it_is_the_merges_own(bool own, int deletes)
    {
        // Arrange
        var client = _mocker.GetMock<IKVClient>();
        client.Setup(x => x.Read(_key, _namespace)).ReturnsAsync(own ? _namespace : _page);
        client.Setup(x => x.Delete(_key, _namespace)).ReturnsAsync(new DeleteResult(true));
        _mocker.Use(Options.Create(new RedirectOptions { KVRedirectNamespaceId = _namespace }));
        var service = _mocker.CreateInstance<RedirectService>();

        // Act
        var removed = await service.RemovePodcastRedirect(new PodcastRedirect(_key, _namespace));

        // Assert
        removed.Should().BeTrue();
        client.Verify(x => x.Delete(_key, _namespace), Times.Exactly(deletes));
    }

    [Fact(DisplayName = "A key holding '?', '#' or '/' is deleted as that key, not as a shorter one (#2181).")]
    public async Task deleted_key_is_escaped()
    {
        // Arrange
        var name = $"{_key}? {_page}#1/2";
        Uri? requested = null;
        var handler = new Handler(request =>
        {
            requested = request.RequestUri;
            return (HttpStatusCode.OK, "");
        });

        // Act
        await Client(handler).Delete(name, _namespace);

        // Assert
        requested!.AbsoluteUri.Should().EndWith($"/values/{Uri.EscapeDataString(name)}");
        requested.Query.Should().BeEmpty();
        requested.Fragment.Should().BeEmpty();
    }
}
