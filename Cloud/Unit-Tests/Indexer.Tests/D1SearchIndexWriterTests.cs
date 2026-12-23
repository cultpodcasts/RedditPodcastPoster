using System.Net;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Auth0.Configuration;
using RedditPodcastPoster.EdgeApi.Configuration;
using RedditPodcastPoster.EntitySearchIndexer.D1Search;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using Xunit;

namespace Indexer.Tests;

public class D1SearchIndexWriterTests
{
    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private readonly RecordingHandler _handler = new();
    private readonly D1SearchOptions _options;
    private readonly D1SearchConnection _connection;
    private readonly ApiOptions _api = new() { Endpoint = new Uri("https://api.example.test/") };
    private readonly Auth0Options _auth0 = new()
    {
        Domain = "auth.example.test",
        Audience = "https://api.example.test/",
        ClientId = "curator-client-id",
        ClientSecret = "curator-client-secret"
    };

    public D1SearchIndexWriterTests()
    {
        _options = Configured();
        _connection = Connection();
        _mocker.Use(_connection);
        _mocker.Use(TimeProvider.System);
        _mocker.GetMock<IHttpClientFactory>()
            .Setup(f => f.CreateClient(D1SearchIndexWriter.HttpClientName))
            .Returns(() => new HttpClient(_handler, disposeHandler: false));
        _mocker.GetMock<ID1SearchTokenSource>()
            .Setup(t => t.GetToken(It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => _fixture.CreateTitle());
    }

    [Fact(DisplayName =
        "The writer splits 250 upserts into requests of at most 100 upserts each, because the search Worker refuses a " +
        "larger body, and reports the summed outcome.")]
    public async Task chunks_upserts_into_requests_of_100()
    {
        // Arrange
        var upserts = Enumerable.Range(0, 250).Select(_ => Document()).ToArray();
        var sut = _mocker.CreateInstance<D1SearchIndexWriter>();

        // Act
        var result = await sut.Write(upserts, [], CancellationToken.None);

        // Assert
        _handler.Bodies.Select(b => b.GetProperty("upserts").GetArrayLength()).Should().Equal(100, 100, 50);
        result.Succeeded.Should().BeTrue();
        result.Upserted.Should().Be(250);
        _handler.Paths.Should().OnlyContain(p => p == "/search/admin/docs");
    }

    [Fact(DisplayName =
        "A rebuild load posts the rebuild id and the documents to the Worker's rebuild docs route, because the shadow " +
        "tables only accept documents for the rebuild that created them.")]
    public async Task rebuild_load_posts_to_the_rebuild_route()
    {
        // Arrange
        var rebuildId = _fixture.CreateGuid().ToString();
        var sut = _mocker.CreateInstance<D1SearchIndexWriter>();

        // Act
        var outcome = await sut.Load(rebuildId, [Document(), Document()], CancellationToken.None);

        // Assert
        outcome.Upserted.Should().Be(2);
        _handler.Paths.Should().Equal("/search/admin/rebuild/docs");
        _handler.Bodies.Single().GetProperty("rebuildId").GetString().Should().Be(rebuildId);
        _handler.Bodies.Single().GetProperty("upserts").GetArrayLength().Should().Be(2);
    }

    [Fact(DisplayName =
        "A swap the Worker answers with 409 throws a conflict and is sent once, because a swap changes the index and " +
        "the rebuilder decides what to do from the rebuild state, not a blind retry.")]
    public async Task rebuild_swap_conflict_is_not_retried()
    {
        // Arrange
        _handler.Statuses.Enqueue(HttpStatusCode.Conflict);
        var sut = _mocker.CreateInstance<D1SearchIndexWriter>();
        var expected = new D1SearchRebuildExpectation(10, new Dictionary<string, int> { ["Episode"] = 10 }, 0, 0.05);

        // Act
        var act = () => sut.Swap(_fixture.CreateGuid().ToString(), expected, CancellationToken.None);

        // Assert
        var thrown = await act.Should().ThrowAsync<D1SearchHttpException>();
        D1SearchIndexWriter.IsRebuildConflict(thrown.Which).Should().BeTrue();
        _handler.Paths.Should().Equal("/search/admin/rebuild/swap");
        _handler.Bodies.Single().GetProperty("expectedKinds").GetProperty("Episode").GetInt32().Should().Be(10);
    }

    [Theory(DisplayName =
        "A sync that is switched off, or switched on without credentials, never calls the search Worker, because the " +
        "D1 sync must stay inert until SP-2.5 has delivered the writer's credentials and Jon has enabled it.")]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task skips_a_disabled_or_unconfigured_sync(bool enabled, bool hasSecret)
    {
        // Arrange
        _options.Enabled = enabled;
        _options.ClientSecret = hasSecret ? _fixture.CreateTitle() : string.Empty;
        var sut = _mocker.CreateInstance<D1SearchIndexWriter>();

        // Act
        var result = await sut.Write([Document()], [_fixture.CreateGuid().ToString()], CancellationToken.None);

        // Assert
        sut.IsActive.Should().BeFalse();
        result.Ran.Should().BeFalse();
        _handler.Bodies.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "The D1SearchReconcile console's writer is active with Enabled off, because the console does not use the " +
        "Functions switch and stays dry unless --write.")]
    public async Task console_writer_is_active_when_enabled_is_off()
    {
        // Arrange
        _options.Enabled = false;
        _connection.RequireEnabled = false;
        var sut = _mocker.CreateInstance<D1SearchIndexWriter>();

        // Act
        var result = await sut.Write([Document()], [], CancellationToken.None);

        // Assert
        sut.IsActive.Should().BeTrue();
        result.Ran.Should().BeTrue();
        result.Succeeded.Should().BeTrue();
        _handler.Paths.Should().Equal("/search/admin/docs");
    }

    [Fact(DisplayName =
        "The D1SearchReconcile console's writer stays inactive without d1Search:ClientSecret, because user secrets " +
        "must still supply the search-index-writer credentials.")]
    public async Task console_writer_skips_when_the_writer_secret_is_missing()
    {
        // Arrange
        _options.Enabled = false;
        _options.ClientSecret = string.Empty;
        _connection.RequireEnabled = false;
        var sut = _mocker.CreateInstance<D1SearchIndexWriter>();

        // Act
        var result = await sut.Write([Document()], [], CancellationToken.None);

        // Assert
        sut.IsActive.Should().BeFalse();
        result.Ran.Should().BeFalse();
        _handler.Bodies.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "The writer talks to api:Endpoint and does not need a d1Search endpoint, because the host is reused from " +
        "the existing api settings.")]
    public async Task writes_to_the_api_endpoint()
    {
        // Arrange
        var sut = _mocker.CreateInstance<D1SearchIndexWriter>();

        // Act
        await sut.Write([Document()], [], CancellationToken.None);

        // Assert
        _handler.Hosts.Should().Equal("api.example.test");
    }

    [Fact(DisplayName =
        "A 503 from the search Worker is retried once and the write succeeds, because D1 writes are idempotent and " +
        "the Worker uses 503 for a retryable D1 failure.")]
    public async Task retries_a_503_once()
    {
        // Arrange
        _handler.Statuses.Enqueue(HttpStatusCode.ServiceUnavailable);
        var sut = _mocker.CreateInstance<D1SearchIndexWriter>();

        // Act
        var result = await sut.Write([Document()], [], CancellationToken.None);

        // Assert
        _handler.Bodies.Should().HaveCount(2);
        result.Succeeded.Should().BeTrue();
    }

    [Fact(DisplayName =
        "A Cloudflare challenge page fails the write as a challenge, without a retry, because Bot Fight Mode repeats " +
        "the challenge and the fix is the bypass host, not another attempt.")]
    public async Task a_cloudflare_challenge_is_reported_and_not_retried()
    {
        // Arrange
        _handler.HtmlBodies.Enqueue("<!DOCTYPE html><html><title>Just a moment...</title></html>");
        var sut = _mocker.CreateInstance<D1SearchIndexWriter>();

        // Act
        var result = await sut.Write([Document()], [], CancellationToken.None);

        // Assert
        _handler.Bodies.Should().HaveCount(1);
        result.Succeeded.Should().BeFalse();
        result.Error.Should().Contain("Cloudflare Bot Fight challenge");
    }

    [Fact(DisplayName =
        "A 400 from the search Worker fails the write without throwing and without a retry, because a D1 failure " +
        "must never break Azure indexing and a bad body will not get better.")]
    public async Task a_400_fails_the_write_without_throwing()
    {
        // Arrange
        _handler.Statuses.Enqueue(HttpStatusCode.BadRequest);
        var sut = _mocker.CreateInstance<D1SearchIndexWriter>();

        // Act
        var result = await sut.Write([Document()], [], CancellationToken.None);

        // Assert
        _handler.Bodies.Should().HaveCount(1);
        result.Succeeded.Should().BeFalse();
        result.Error.Should().Contain("HTTP 400");
    }

    [Fact(DisplayName =
        "A 401 drops the cached Auth0 token, because a rotated secret or rebuilt client must get a fresh token on " +
        "the next write.")]
    public async Task a_401_invalidates_the_cached_token()
    {
        // Arrange
        _handler.Statuses.Enqueue(HttpStatusCode.Unauthorized);
        var sut = _mocker.CreateInstance<D1SearchIndexWriter>();

        // Act
        var result = await sut.Write([Document()], [], CancellationToken.None);

        // Assert
        result.Succeeded.Should().BeFalse();
        _mocker.GetMock<ID1SearchTokenSource>().Verify(t => t.Invalidate(), Times.Once);
    }

    [Fact(DisplayName =
        "A token failure fails the write without throwing, because Auth0 being down must not break Azure indexing.")]
    public async Task a_token_failure_does_not_throw()
    {
        // Arrange
        _mocker.GetMock<ID1SearchTokenSource>()
            .Setup(t => t.GetToken(It.IsAny<CancellationToken>()))
            .ThrowsAsync(new D1SearchWriteException(_fixture.CreateTitle()));
        var sut = _mocker.CreateInstance<D1SearchIndexWriter>();

        // Act
        var result = await sut.Write([Document()], [], CancellationToken.None);

        // Assert
        result.Succeeded.Should().BeFalse();
        _handler.Bodies.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "Each id is sent once: the last upsert of an id wins and an id both upserted and deleted is upserted, because " +
        "the search Worker rejects a request that names an id twice.")]
    public async Task sends_each_id_once()
    {
        // Arrange
        var id = _fixture.CreateGuid().ToString();
        var first = Document(id);
        var last = Document(id);
        var sut = _mocker.CreateInstance<D1SearchIndexWriter>();

        // Act
        await sut.Write([first, last], [id, id], CancellationToken.None);

        // Assert
        var body = _handler.Bodies.Single();
        body.GetProperty("upserts").EnumerateArray().Select(d => d.GetProperty("title").GetString())
            .Should().Equal(last.Title);
        body.GetProperty("deletes").GetArrayLength().Should().Be(0);
    }

    [Fact(DisplayName =
        "The inventory pages through GET search/admin/docs/inventory, passing next back as after until it is null, " +
        "because the reconcile needs every id in the index and a page holds at most 5000.")]
    public async Task reads_the_whole_inventory_page_by_page()
    {
        // Arrange
        var first = _fixture.CreateGuid().ToString();
        var second = _fixture.CreateGuid().ToString();
        _handler.InventoryPages.Enqueue($"{{\"items\":[{{\"id\":\"{first}\",\"modifiedAt\":5}}],\"next\":\"{first}\"}}");
        _handler.InventoryPages.Enqueue($"{{\"items\":[{{\"id\":\"{second}\",\"modifiedAt\":7}}],\"next\":null}}");
        var sut = _mocker.CreateInstance<D1SearchIndexWriter>();

        // Act
        var inventory = await sut.ReadInventory(CancellationToken.None);

        // Assert
        inventory.Should().BeEquivalentTo(new Dictionary<string, long> { [first] = 5, [second] = 7 });
        _handler.Paths.Should().OnlyContain(p => p == "/search/admin/docs/inventory");
        _handler.Queries.Should().Equal("?limit=5000", $"?limit=5000&after={first}");
    }

    [Fact(DisplayName =
        "Asking for the inventory when the sync is not enabled and configured throws, because a reconcile without the " +
        "whole inventory would treat live documents as orphans.")]
    public async Task inventory_when_not_configured_throws()
    {
        // Arrange
        _options.Enabled = false;
        var sut = _mocker.CreateInstance<D1SearchIndexWriter>();

        // Act
        var act = () => sut.ReadInventory(CancellationToken.None);

        // Assert
        await act.Should().ThrowAsync<D1SearchWriteException>();
        _handler.Paths.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "With d1Search:SendPodcastIds on, the request carries podcastSpotifyId and podcastYouTubeId when the document " +
        "has them, because the search Worker stores the parent podcast ids from those keys (#1706).")]
    public async Task sends_the_podcast_id_keys_when_the_flag_is_on_and_the_ids_are_present()
    {
        // Arrange
        _options.SendPodcastIds = true;
        var sut = _mocker.CreateInstance<D1SearchIndexWriter>();
        var document = DocumentWithPodcastIds("4mhwtKjyV3b5JgS2Ck7yqB", "UCabcdefghijklmnopqrstuv");

        // Act
        await sut.Write([document], [], CancellationToken.None);

        // Assert
        var sent = _handler.Bodies.Single().GetProperty("upserts")[0];
        sent.GetProperty("podcastSpotifyId").GetString().Should().Be("4mhwtKjyV3b5JgS2Ck7yqB");
        sent.GetProperty("podcastYouTubeId").GetString().Should().Be("UCabcdefghijklmnopqrstuv");
    }

    [Fact(DisplayName =
        "With d1Search:SendPodcastIds on, a document without podcast ids sends neither key, because a missing id is " +
        "absent on the wire, not an empty string (#1706).")]
    public async Task omits_the_podcast_id_keys_when_the_flag_is_on_and_the_ids_are_missing()
    {
        // Arrange
        _options.SendPodcastIds = true;
        var sut = _mocker.CreateInstance<D1SearchIndexWriter>();

        // Act
        await sut.Write([Document()], [], CancellationToken.None);

        // Assert
        var sent = _handler.Bodies.Single().GetProperty("upserts")[0];
        sent.TryGetProperty("podcastSpotifyId", out _).Should().BeFalse();
        sent.TryGetProperty("podcastYouTubeId", out _).Should().BeFalse();
    }

    [Fact(DisplayName =
        "With d1Search:SendPodcastIds off, neither podcast id key is sent even when the document has them, so the writer " +
        "can be used against a search Worker that rejects unknown keys (#1706).")]
    public async Task sends_no_podcast_id_keys_when_the_flag_is_off()
    {
        // Arrange
        _options.SendPodcastIds = false;
        var sut = _mocker.CreateInstance<D1SearchIndexWriter>();
        var document = DocumentWithPodcastIds("4mhwtKjyV3b5JgS2Ck7yqB", "UCabcdefghijklmnopqrstuv");

        // Act
        var result = await sut.Write([document], [], CancellationToken.None);

        // Assert
        result.Succeeded.Should().BeTrue();
        var sent = _handler.Bodies.Single().GetProperty("upserts")[0];
        sent.TryGetProperty("podcastSpotifyId", out _).Should().BeFalse();
        sent.TryGetProperty("podcastYouTubeId", out _).Should().BeFalse();
        sent.GetProperty("title").GetString().Should().Be(document.Title);
    }

    [Fact(DisplayName =
        "With d1Search:SendPodcastIds off, a rebuild load also sends neither podcast id key, because every body the " +
        "writer sends goes through one gate (#1706).")]
    public async Task rebuild_load_sends_no_podcast_id_keys_when_the_flag_is_off()
    {
        // Arrange
        _options.SendPodcastIds = false;
        var sut = _mocker.CreateInstance<D1SearchIndexWriter>();
        var document = DocumentWithPodcastIds("4mhwtKjyV3b5JgS2Ck7yqB", "UCabcdefghijklmnopqrstuv");

        // Act
        await sut.Load(_fixture.CreateGuid().ToString(), [document], CancellationToken.None);

        // Assert
        var sent = _handler.Bodies.Single().GetProperty("upserts")[0];
        sent.TryGetProperty("podcastSpotifyId", out _).Should().BeFalse();
        sent.TryGetProperty("podcastYouTubeId", out _).Should().BeFalse();
    }

    [Fact(DisplayName =
        "A writer with no SendPodcastIds setting of its own sends the podcast ids, because the search Worker's upsert " +
        "writes every column and an omitted key would write NULL over a stored id (#1706).")]
    public void sends_podcast_ids_unless_switched_off()
    {
        // Arrange
        var sut = new D1SearchOptions();

        // Act
        var sends = sut.SendPodcastIds;

        // Assert
        sends.Should().BeTrue();
    }

    private D1SearchOptions Configured() => new()
    {
        Enabled = true,
        ClientId = _fixture.CreateTitle(),
        ClientSecret = _fixture.CreateTitle(),
        RetryDelayMilliseconds = 0
    };

    private D1SearchConnection Connection(bool requireEnabled = true) =>
        new(_options, _api, _auth0, requireEnabled);

    private D1SearchDocument DocumentWithPodcastIds(string spotifyId, string youTubeId) => new()
    {
        Id = _fixture.CreateGuid().ToString(),
        Title = _fixture.CreateTitle(),
        Release = DateTimeOffset.UtcNow,
        Duration = "00:10:00",
        ModifiedAt = 1,
        PodcastSpotifyId = spotifyId,
        PodcastYouTubeId = youTubeId
    };

    private D1SearchDocument Document(string? id = null) => new()
    {
        Id = id ?? _fixture.CreateGuid().ToString(),
        Title = _fixture.CreateTitle(),
        Release = DateTimeOffset.UtcNow,
        Duration = "00:10:00",
        ModifiedAt = 1
    };

    /// <summary>Records each request body and answers with queued statuses, then 200 with an outcome.</summary>
    private sealed class RecordingHandler : HttpMessageHandler
    {
        public Queue<HttpStatusCode> Statuses { get; } = new();
        public Queue<string> HtmlBodies { get; } = new();
        public Queue<string> InventoryPages { get; } = new();
        public List<string> Queries { get; } = [];
        public List<JsonElement> Bodies { get; } = [];
        public List<string> Paths { get; } = [];
        public List<string> Hosts { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Hosts.Add(request.RequestUri!.Host);
            if (request.Method == HttpMethod.Get)
            {
                Paths.Add(request.RequestUri!.AbsolutePath);
                Queries.Add(request.RequestUri.Query);
                return new HttpResponseMessage(HttpStatusCode.OK)
                    { Content = new StringContent(InventoryPages.Dequeue(), Encoding.UTF8, "application/json") };
            }

            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
            Bodies.Add(body.RootElement.Clone());
            Paths.Add(request.RequestUri!.AbsolutePath);
            if (HtmlBodies.TryDequeue(out var html))
            {
                return new HttpResponseMessage(HttpStatusCode.Forbidden)
                    { Content = new StringContent(html, Encoding.UTF8, "text/html") };
            }

            if (Statuses.TryDequeue(out var status))
            {
                return new HttpResponseMessage(status)
                    { Content = new StringContent("{\"error\":{\"code\":\"\",\"message\":\"x\"}}", Encoding.UTF8, "application/json") };
            }

            var upserts = body.RootElement.GetProperty("upserts").GetArrayLength();
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    $"{{\"upserted\":{upserts},\"deleted\":0,\"stale\":[],\"notFound\":[]}}", Encoding.UTF8, "application/json")
            };
        }
    }
}
