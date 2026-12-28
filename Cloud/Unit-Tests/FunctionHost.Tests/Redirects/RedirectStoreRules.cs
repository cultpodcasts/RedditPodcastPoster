using System.Net;
using System.Text;
using System.Text.Json;
using AutoFixture;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.CloudflareRedirect.Models;
using RedditPodcastPoster.CloudflareRedirect.Services;
using RedditPodcastPoster.EdgeApi.Configuration;
using RedditPodcastPoster.EdgeApi.Identity;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using Xunit;

namespace FunctionHost.Tests.Redirects;

/// <summary>#2193: redirects go through the api Worker, not api.cloudflare.com.</summary>
public class RedirectStoreRules
{
    private readonly Fixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private readonly Uri _endpoint;
    private readonly string _token;
    private readonly List<(HttpMethod Method, Uri Uri, string? Authorization, string Body)> _sent = [];
    private HttpStatusCode _status = HttpStatusCode.OK;
    private string _body = "{\"redirects\":[]}";

    public RedirectStoreRules()
    {
        _endpoint = new Uri($"https://{_fixture.Create<Guid>():N}.example/");
        _token = _fixture.Create<string>();
        _mocker.GetMock<IApiWorkerIdentityToken>().Setup(x => x.IsEnabled).Returns(true);
        _mocker.GetMock<IApiWorkerIdentityToken>()
            .Setup(x => x.GetToken(It.IsAny<CancellationToken>()))
            .ReturnsAsync(_token);
    }

    private sealed class Handler(Func<HttpRequestMessage, Task<HttpResponseMessage>> answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            answer(request);
    }

    private ApiWorkerRedirectStore Worker() => new(
        new HttpClient(new Handler(async request =>
        {
            _sent.Add((request.Method, request.RequestUri!, request.Headers.Authorization?.ToString(),
                request.Content is null ? "" : await request.Content.ReadAsStringAsync()));
            return new HttpResponseMessage(_status) { Content = new StringContent(_body, Encoding.UTF8) };
        })),
        Options.Create(new ApiOptions { Endpoint = _endpoint }),
        _mocker.Get<IApiWorkerIdentityToken>(),
        NullLogger<ApiWorkerRedirectStore>.Instance);

    [Fact(DisplayName = "Redirects are read from the api Worker with the managed identity token.")]
    public async Task reads_from_the_worker()
    {
        // Arrange
        var key = _fixture.Create<string>();
        var value = _fixture.Create<string>();
        _body = JsonSerializer.Serialize(new { redirects = new[] { new { key, value } } });

        // Act
        var redirects = await Worker().ReadAll();

        // Assert
        redirects.Should().ContainSingle().Which.Should().Be(KeyValuePair.Create(key, value));
        var sent = _sent.Should().ContainSingle().Subject;
        sent.Method.Should().Be(HttpMethod.Get);
        sent.Uri.Should().Be(new Uri(_endpoint, "private/redirects"));
        sent.Authorization.Should().Be($"Bearer {_token}");
    }

    [Theory(DisplayName = "A refused or unserved read fails; it is never an empty redirect list.")]
    [InlineData(HttpStatusCode.Unauthorized, "{}")]
    [InlineData(HttpStatusCode.Forbidden, "<!DOCTYPE html>")]
    [InlineData(HttpStatusCode.BadGateway, "{\"redirects\":[]}")]
    [InlineData(HttpStatusCode.OK, "{}")]
    [InlineData(HttpStatusCode.OK, "<!DOCTYPE html>")]
    public async Task failed_read_throws(HttpStatusCode status, string body)
    {
        // Arrange
        _status = status;
        _body = body;

        // Act
        var act = () => Worker().ReadAll();

        // Assert
        await act.Should().ThrowAsync<Exception>();
    }

    [Theory(DisplayName = "A write the Worker does not accept with 202 fails; it is not reported as written (#2206).")]
    [InlineData(HttpStatusCode.OK)]
    [InlineData(HttpStatusCode.BadGateway)]
    public async Task unaccepted_write_throws(HttpStatusCode status)
    {
        // Arrange
        _status = status;
        var redirects = new Dictionary<string, string> { [_fixture.Create<string>()] = _fixture.Create<string>() };

        // Act
        var act = () => Worker().Write(redirects);

        // Assert
        (await act.Should().ThrowAsync<HttpRequestException>()).Which.StatusCode.Should().Be(status);
    }

    [Fact(DisplayName = "A write larger than the Worker takes is sent in batches.")]
    public async Task large_write_is_batched()
    {
        // Arrange
        _status = HttpStatusCode.Accepted;
        var redirects = Enumerable.Range(0, ApiWorkerRedirectStore.MaxWritesPerRequest + 1)
            .ToDictionary(x => $"tv/{x}", _ => _fixture.Create<string>());

        // Act
        await Worker().Write(redirects);

        // Assert
        _sent.Should().HaveCount(2).And.OnlyContain(x => x.Method == HttpMethod.Put);
    }

    [Fact(DisplayName = "Without the managed identity nothing is sent: there is no other credential for redirects.")]
    public async Task no_identity_sends_nothing()
    {
        // Arrange
        _mocker.GetMock<IApiWorkerIdentityToken>().Setup(x => x.IsEnabled).Returns(false);

        // Act
        var act = () => Worker().ReadAll();

        // Assert
        await act.Should().ThrowAsync<InvalidOperationException>();
        _sent.Should().BeEmpty();
    }

    [Fact(DisplayName = "A redirect just written is in the list even while the Worker's list does not have it yet, " +
                        "so the loop guard refuses the reverse rename.")]
    public async Task recent_write_is_seen_by_the_loop_guard()
    {
        // Arrange
        var oldName = _fixture.Create<string>();
        var newName = _fixture.Create<string>();
        var noted = new Dictionary<string, string>();
        _mocker.Use(TimeProvider.System);
        _mocker.GetMock<IRedirectStore>()
            .Setup(x => x.ReadAll())
            .ReturnsAsync(new Dictionary<string, string>());
        _mocker.GetMock<IRecentRedirectStore>()
            .Setup(x => x.Record(It.IsAny<IReadOnlyDictionary<string, string>>(), It.IsAny<DateTime>(),
                It.IsAny<DateTime>()))
            .Callback((IReadOnlyDictionary<string, string> writes, DateTime _, DateTime _) =>
            {
                foreach (var write in writes)
                {
                    noted[write.Key] = write.Value;
                }
            });
        _mocker.GetMock<IRecentRedirectStore>()
            .Setup(x => x.GetSince(It.IsAny<DateTime>()))
            .ReturnsAsync(noted);
        var service = new RedirectService(
            _mocker.CreateInstance<RecentWritesRedirectStore>(), NullLogger<RedirectService>.Instance);
        await service.CreatePodcastRedirect(new PodcastRedirect(oldName, newName));

        // Act
        var reverse = await service.CreatePodcastRedirect(new PodcastRedirect(newName, oldName));

        // Assert
        reverse.Should().BeFalse();
    }

    [Fact(DisplayName = "When the recent writes cannot be read, the redirect list cannot be read either.")]
    public async Task unreadable_recent_writes_fail_the_read()
    {
        // Arrange
        _mocker.Use(TimeProvider.System);
        _mocker.GetMock<IRecentRedirectStore>()
            .Setup(x => x.GetSince(It.IsAny<DateTime>()))
            .ThrowsAsync(new TimeoutException());

        // Act
        var act = () => _mocker.CreateInstance<RecentWritesRedirectStore>().ReadAll();

        // Assert
        await act.Should().ThrowAsync<TimeoutException>();
    }

    [Fact(DisplayName = "A repoint whose write fails writes the same keys when re-run: an unconfirmed write is " +
                        "not noted, so it cannot look already done (the TV rows are deleted after a repoint).")]
    public async Task failed_repoint_is_written_again_on_rerun()
    {
        // Arrange
        var oldName = _fixture.Create<string>();
        var earlier = $"tv/{_fixture.Create<string>()}";
        var moved = CatalogueRedirect.TvShowToNewsShow(oldName, _fixture.Create<string>(), _fixture.Create<string>());
        var stored = new Dictionary<string, string> { [earlier] = oldName };
        var noted = new Dictionary<string, string>();
        var writes = new List<IReadOnlyDictionary<string, string>>();
        _mocker.Use(TimeProvider.System);
        _mocker.GetMock<IRedirectStore>()
            .Setup(x => x.ReadAll())
            .ReturnsAsync(() => new Dictionary<string, string>(stored));
        _mocker.GetMock<IRedirectStore>()
            .Setup(x => x.Write(It.IsAny<IReadOnlyDictionary<string, string>>()))
            .Returns((IReadOnlyDictionary<string, string> redirects) =>
            {
                writes.Add(redirects);
                return writes.Count == 1
                    ? Task.FromException(new HttpRequestException(_fixture.Create<string>()))
                    : Task.CompletedTask;
            });
        _mocker.GetMock<IRecentRedirectStore>()
            .Setup(x => x.Record(It.IsAny<IReadOnlyDictionary<string, string>>(), It.IsAny<DateTime>(),
                It.IsAny<DateTime>()))
            .Callback((IReadOnlyDictionary<string, string> written, DateTime _, DateTime _) =>
            {
                foreach (var write in written)
                {
                    noted[write.Key] = write.Value;
                }
            });
        _mocker.GetMock<IRecentRedirectStore>()
            .Setup(x => x.GetSince(It.IsAny<DateTime>()))
            .ReturnsAsync(noted);
        var service = new RedirectService(
            _mocker.CreateInstance<RecentWritesRedirectStore>(), NullLogger<RedirectService>.Instance);
        var first = () => service.RepointTvRedirects(moved);
        await first.Should().ThrowAsync<HttpRequestException>();

        // Act
        var again = await service.RepointTvRedirects(moved);

        // Assert
        again.Should().Equal(earlier);
        writes.Should().HaveCount(2);
        writes[1].Should().BeEquivalentTo(writes[0]);
    }

    [Fact(DisplayName = "When a later batch of a write fails, the batches already written are noted and the failed " +
                        "one is not.")]
    public async Task batches_before_a_failure_are_noted()
    {
        // Arrange
        var redirects = Enumerable.Range(0, ApiWorkerRedirectStore.MaxWritesPerRequest + 1)
            .ToDictionary(x => $"tv/{x}", _ => _fixture.Create<string>());
        _mocker.Use(TimeProvider.System);
        _mocker.GetMock<IRedirectStore>()
            .SetupSequence(x => x.Write(It.IsAny<IReadOnlyDictionary<string, string>>()))
            .Returns(Task.CompletedTask)
            .ThrowsAsync(new HttpRequestException(_fixture.Create<string>()));

        // Act
        var act = () => _mocker.CreateInstance<RecentWritesRedirectStore>().Write(redirects);

        // Assert
        await act.Should().ThrowAsync<HttpRequestException>();
        _mocker.GetMock<IRecentRedirectStore>().Verify(
            x => x.Record(
                It.Is<IReadOnlyDictionary<string, string>>(w => w.Count == ApiWorkerRedirectStore.MaxWritesPerRequest),
                It.IsAny<DateTime>(), It.IsAny<DateTime>()),
            Times.Once);
    }

    [Fact(DisplayName = "A redirect that was written is not reported as failed because noting it failed.")]
    public async Task unnoted_write_still_succeeds()
    {
        // Arrange
        var redirects = new Dictionary<string, string> { [_fixture.Create<string>()] = _fixture.Create<string>() };
        _mocker.Use(TimeProvider.System);
        _mocker.GetMock<IRecentRedirectStore>()
            .Setup(x => x.Record(It.IsAny<IReadOnlyDictionary<string, string>>(), It.IsAny<DateTime>(),
                It.IsAny<DateTime>()))
            .ThrowsAsync(new TimeoutException());

        // Act
        var act = () => _mocker.CreateInstance<RecentWritesRedirectStore>().Write(redirects);

        // Assert
        await act.Should().NotThrowAsync();
        _mocker.GetMock<IRedirectStore>()
            .Verify(x => x.Write(It.IsAny<IReadOnlyDictionary<string, string>>()), Times.Once);
    }
}
