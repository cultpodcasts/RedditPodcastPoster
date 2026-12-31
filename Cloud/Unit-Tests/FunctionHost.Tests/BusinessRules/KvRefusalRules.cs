using RedditPodcastPoster.Cloudflare.Models;
using System.Net;
using System.Text;
using System.Text.Json;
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
        var client = Client(new Handler(_ => (HttpStatusCode.OK, Values())));

        // Act
        var value = await client.Read(_key, _namespace);

        // Assert
        value.Should().BeNull();
    }

    [Theory(DisplayName = "A refusal is logged as the operation that was refused, with a shortened response body.")]
    [InlineData(true, "list-keys")]
    [InlineData(false, "read-values")]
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

    private static string Values(params (string Key, string? Value)[] values) => JsonSerializer.Serialize(new
    {
        success = true,
        result = new { values = values.ToDictionary(x => x.Key, x => x.Value) }
    });

    private static string Keys(IEnumerable<string> names, string? cursor = null) => JsonSerializer.Serialize(new
    {
        success = true,
        result = names.Select(name => new { name }),
        result_info = new { cursor }
    });

    /// <summary>A store that, as the edge did, refuses any request with a key in its path (#2258).</summary>
    private sealed class Store(IReadOnlyDictionary<string, string> records, int pageSize)
    {
        public List<int> BatchSizes { get; } = [];

        public (HttpStatusCode, string) Answer(HttpRequestMessage request)
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.Contains("/values/"))
            {
                return (HttpStatusCode.Forbidden, "<!DOCTYPE html>");
            }

            if (path.EndsWith("/keys"))
            {
                var query = request.RequestUri.Query;
                var from = query.Length == 0 ? 0 : int.Parse(query["?cursor=".Length..]);
                var next = from + pageSize < records.Count ? (from + pageSize).ToString() : "";
                return (HttpStatusCode.OK, Keys(records.Keys.Skip(from).Take(pageSize), next));
            }

            using var body = JsonDocument.Parse(request.Content!.ReadAsStringAsync().Result);
            var keys = body.RootElement.GetProperty("keys").EnumerateArray().Select(x => x.GetString()!).ToArray();
            BatchSizes.Add(keys.Length);
            return (HttpStatusCode.OK,
                Values(keys.Select(key => (key, records.GetValueOrDefault(key))).ToArray()));
        }
    }

    [Fact(DisplayName = "A redirect key ending in dots does not block creation.")]
    public async Task key_ending_in_dots_does_not_block_creation()
    {
        // Arrange
        var store = new Store(new Dictionary<string, string> { [$"{_key}..."] = _namespace }, 1000);
        _mocker.Use<IKVClient>(Client(new Handler(store.Answer)));
        _mocker.Use(Options.Create(new RedirectOptions { KVRedirectNamespaceId = _namespace }));
        var service = _mocker.CreateInstance<RedirectService>();

        // Act
        var found = await service.FindLiveCatalogueRedirect(CatalogueRedirectKind.TvShow, Guid.NewGuid().ToString("N"));

        // Assert
        found.Should().BeNull();
    }

    [Fact(DisplayName = "Every listed key is read, across list pages, at most 100 keys a call.")]
    public async Task all_keys_are_read_in_batches()
    {
        // Arrange
        var records = Enumerable.Range(0, 250).ToDictionary(i => $"{_key}-{i}", i => $"{_namespace}-{i}");
        var store = new Store(records, 150);

        // Act
        var all = await Client(new Handler(store.Answer)).GetAll(_namespace);

        // Assert
        all.Should().BeEquivalentTo(records);
        store.BatchSizes.Should().Equal(100, 100, 50);
    }

    [Fact(DisplayName = "A listed key with no value fails the read: a partial list is never returned.")]
    public async Task listed_key_without_a_value_fails()
    {
        // Arrange
        var client = Client(new Handler(request => request.RequestUri!.AbsolutePath.EndsWith("/keys")
            ? (HttpStatusCode.OK, Keys([_key]))
            : (HttpStatusCode.OK, Values())));

        // Act
        var act = () => client.GetAll(_namespace);

        // Assert
        await act.Should().ThrowAsync<InvalidOperationException>();
    }

    [Theory(DisplayName =
        "A bulk write or delete answered 200 succeeds only when it reports success and lists no unsuccessful key.")]
    [InlineData(true, true, false, true)]
    [InlineData(false, true, false, true)]
    [InlineData(true, true, true, false)]
    [InlineData(false, true, true, false)]
    [InlineData(true, false, false, false)]
    [InlineData(false, false, false, false)]
    public async Task bulk_change_reports_unsuccessful_keys(bool delete, bool success, bool unsuccessful, bool expected)
    {
        // Arrange
        var body = JsonSerializer.Serialize(new
        {
            success,
            result = new { unsuccessful_keys = unsuccessful ? new[] { _key } : [] }
        });
        var client = Client(new Handler(_ => (HttpStatusCode.OK, body)));

        // Act
        var applied = delete
            ? (await client.Delete(_key, _namespace)).Success
            : (await client.Write(new KVRecord { Key = _key, Value = _namespace }, _namespace)).Success;

        // Assert
        applied.Should().Be(expected);
    }

    [Theory(DisplayName = "Deleting or writing a redirect sends its key in the body, not in the path (#2258).")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task key_travels_in_the_body(bool delete)
    {
        // Arrange
        var name = $"{_key}? #1/2...";
        Uri? requested = null;
        var sent = "";
        var handler = new Handler(request =>
        {
            requested = request.RequestUri;
            sent = request.Content!.ReadAsStringAsync().Result;
            return (HttpStatusCode.OK, "");
        });
        var client = Client(handler);

        // Act
        if (delete)
        {
            await client.Delete(name, _namespace);
        }
        else
        {
            await client.Write(new KVRecord { Key = name, Value = _namespace }, _namespace);
        }

        // Assert
        requested!.AbsoluteUri.Should().NotContain(_key);
        sent.Should().Contain(_key).And.Contain("#1/2...");
    }
}
