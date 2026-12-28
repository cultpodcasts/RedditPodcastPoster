using System.Net;
using AutoFixture;
using FluentAssertions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Social;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.Twitter.Clients;
using RedditPodcastPoster.Twitter.Configuration;
using RedditPodcastPoster.Twitter.Models;
using RedditPodcastPoster.Twitter.Tests.Fakes;

namespace RedditPodcastPoster.Twitter.Tests;

public class TwitterClientRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private readonly ScriptedHttpHandler _x = new();
    private readonly TwitterOptions _options = new();
    private readonly FakeTimeProvider _time;
    private readonly string _tweet;
    private XApiRateLimitState? _storedRateLimit;

    public TwitterClientRules()
    {
        _time = new FakeTimeProvider(new DateTimeOffset(DomainTestFixture.UtcToday.AddHours(12), TimeSpan.Zero));
        _options.TwitterId = _fixture.Create<long>();
        _tweet = _fixture.Create<string>();
        _mocker.Use(Options.Create(_options));
        _mocker.Use(new HttpClient(_x) {BaseAddress = _options.ApiBaseAddress});
        _mocker.Use<TimeProvider>(_time);
        _mocker.GetMock<IXApiRateLimitStore>()
            .Setup(x => x.GetAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => _storedRateLimit);
        _mocker.GetMock<IXApiRateLimitStore>()
            .Setup(x => x.SaveAsync(It.IsAny<XApiRateLimitState>(), It.IsAny<CancellationToken>()))
            .Callback<XApiRateLimitState, CancellationToken>((state, _) => _storedRateLimit = state)
            .Returns(Task.CompletedTask);
    }

    [Fact(DisplayName = "A post goes to POST https://api.x.com/2/tweets with the text as JSON.")]
    public async Task send_posts_to_api_x_com()
    {
        // Arrange
        _x.Respond(HttpStatusCode.Created, "{\"data\":{\"id\":\"1\"}}");
        var sut = _mocker.CreateInstance<TwitterClient>();

        // Act
        var result = await sut.Send(_tweet);

        // Assert
        result.TweetSendStatus.Should().Be(TweetSendStatus.Sent);
        _x.Requests.Should().ContainSingle();
        _x.Requests[0].Method.Should().Be(HttpMethod.Post);
        _x.Requests[0].Uri.Should().Be(new Uri("https://api.x.com/2/tweets"));
        _x.Requests[0].Body.Should().Contain(_tweet);
    }

    [Fact(DisplayName =
        "A 403 whose JSON detail says duplicate content is reported as DuplicateForbidden, so the episode is marked tweeted rather than retried.")]
    public async Task forbidden_duplicate_detail_is_duplicate()
    {
        // Arrange
        _x.Respond(HttpStatusCode.Forbidden,
            "{\"detail\":\"You are not permitted to create a Tweet with duplicate content.\",\"type\":\"about:blank\",\"title\":\"Forbidden\",\"status\":403}");
        var sut = _mocker.CreateInstance<TwitterClient>();

        // Act
        var result = await sut.Send(_tweet);

        // Assert
        result.TweetSendStatus.Should().Be(TweetSendStatus.DuplicateForbidden);
    }

    [Fact(DisplayName =
        "A 403 that only mentions duplicate content outside the error fields is not a duplicate, so the send is AuthenticationFailed and the run stops.")]
    public async Task forbidden_without_duplicate_detail_is_authentication_failed()
    {
        // Arrange
        _x.Respond(HttpStatusCode.Forbidden,
            "{\"detail\":\"You are not permitted to perform this action.\",\"title\":\"Forbidden\",\"status\":403,\"note\":\"duplicate content\"}");
        var sut = _mocker.CreateInstance<TwitterClient>();

        // Act
        var result = await sut.Send(_tweet);

        // Assert
        result.TweetSendStatus.Should().Be(TweetSendStatus.AuthenticationFailed);
    }

    [Theory(DisplayName =
        "A 5xx answer to a post is reported as ServerError, so the run stops instead of posting the next candidate into the same outage, and the post is not re-sent by the client.")]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.BadGateway)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    public async Task server_error_is_reported_and_not_retried(HttpStatusCode status)
    {
        // Arrange
        _x.Respond(status, "{\"title\":\"Service Unavailable\"}");
        var sut = _mocker.CreateInstance<TwitterClient>();

        // Act
        var result = await sut.Send(_tweet);

        // Assert
        result.TweetSendStatus.Should().Be(TweetSendStatus.ServerError);
        _x.Requests.Should().ContainSingle();
    }

    [Fact(DisplayName =
        "When the request to X times out, then Send reports Timeout without re-sending, because X may have accepted the post and the run must stop.")]
    public async Task timeout_is_reported_and_not_retried()
    {
        // Arrange
        _x.Throw(new TaskCanceledException(_fixture.Create<string>(), new TimeoutException()));
        var sut = _mocker.CreateInstance<TwitterClient>();

        // Act
        var result = await sut.Send(_tweet);

        // Assert
        result.TweetSendStatus.Should().Be(TweetSendStatus.Timeout);
        _x.Requests.Should().ContainSingle();
    }

    [Fact(DisplayName =
        "When the caller cancels the send, then the cancellation propagates and is not reported as a timeout, because only X's own timeout means the post may be live.")]
    public async Task caller_cancellation_is_not_a_timeout()
    {
        // Arrange
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        _x.Throw(new TaskCanceledException());
        var sut = _mocker.CreateInstance<TwitterClient>();

        // Act
        var send = () => sut.Send(_tweet, cancelled.Token);

        // Assert
        await send.Should().ThrowAsync<TaskCanceledException>();
    }

    [Fact(DisplayName =
        "When a TaskCanceledException has no TimeoutException inner and the caller did not cancel, then it propagates instead of becoming Timeout, because only HttpClient's timeout shape means the post may be live.")]
    public async Task bare_task_canceled_without_timeout_inner_is_not_a_timeout()
    {
        // Arrange
        _x.Throw(new TaskCanceledException(_fixture.Create<string>()));
        var sut = _mocker.CreateInstance<TwitterClient>();

        // Act
        var send = () => sut.Send(_tweet);

        // Assert
        await send.Should().ThrowAsync<TaskCanceledException>();
        _x.Requests.Should().ContainSingle();
    }

    [Theory(DisplayName =
        "When the connection fails after the post may have reached X, then Send reports it like a timeout without re-sending, because the post may be live and billed, so the slot is kept and the run stops.")]
    [InlineData(HttpRequestError.ResponseEnded)]
    [InlineData(HttpRequestError.HttpProtocolError)]
    [InlineData(HttpRequestError.Unknown)]
    public async Task transport_failure_after_sending_may_be_live(HttpRequestError error)
    {
        // Arrange
        _x.Throw(new HttpRequestException(error, _fixture.Create<string>()));
        var sut = _mocker.CreateInstance<TwitterClient>();

        // Act
        var result = await sut.Send(_tweet);

        // Assert
        result.TweetSendStatus.Should().Be(TweetSendStatus.Timeout);
        _x.Requests.Should().ContainSingle();
    }

    [Theory(DisplayName =
        "When the request provably never reached X, then the failure propagates as before, so the reserved slot is given back.")]
    [InlineData(HttpRequestError.NameResolutionError)]
    [InlineData(HttpRequestError.ConnectionError)]
    [InlineData(HttpRequestError.SecureConnectionError)]
    [InlineData(HttpRequestError.ProxyTunnelError)]
    public async Task transport_failure_before_sending_is_not_a_live_post(HttpRequestError error)
    {
        // Arrange
        _x.Throw(new HttpRequestException(error, _fixture.Create<string>()));
        var sut = _mocker.CreateInstance<TwitterClient>();

        // Act
        var send = () => sut.Send(_tweet);

        // Assert
        await send.Should().ThrowAsync<HttpRequestException>();
    }

    [Fact(DisplayName =
        "A client-forbidden problem type is reported as AuthenticationFailed whatever the HTTP status, because the app may not post at all and the run must stop.")]
    public async Task client_forbidden_problem_type_is_authentication_failed()
    {
        // Arrange
        _x.Respond(HttpStatusCode.BadRequest,
            "{\"title\":\"Client Forbidden\",\"type\":\"https://api.twitter.com/2/problems/client-forbidden\",\"status\":400}");
        var sut = _mocker.CreateInstance<TwitterClient>();

        // Act
        var result = await sut.Send(_tweet);

        // Assert
        result.TweetSendStatus.Should().Be(TweetSendStatus.AuthenticationFailed);
    }

    [Fact(DisplayName = "A 429 is reported as TooManyRequests even when the reset header is malformed.")]
    public async Task too_many_requests_with_bad_reset_header()
    {
        // Arrange
        _x.Respond(HttpStatusCode.TooManyRequests, "{\"title\":\"Too Many Requests\",\"status\":429}",
            new Dictionary<string, string> {["x-rate-limit-reset"] = _fixture.Create<string>()});
        var sut = _mocker.CreateInstance<TwitterClient>();

        // Act
        var result = await sut.Send(_tweet);

        // Assert
        result.TweetSendStatus.Should().Be(TweetSendStatus.TooManyRequests);
        _storedRateLimit.Should().NotBeNull();
        _storedRateLimit!.RateLimitResetUtc.Should().Be(DomainTestFixture.UtcToday.AddHours(13));
    }

    [Fact(DisplayName =
        "A 403 usage-capped problem with no rate-limit headers is reported as PaymentRequired and persists a usage-cap skip until the next UTC month, distinct from a short rate-limit window.")]
    public async Task usage_capped_is_payment_required()
    {
        // Arrange
        _x.Respond(HttpStatusCode.Forbidden,
            $"{{\"title\":\"UsageCapExceeded\",\"type\":\"{XApiProblem.UsageCappedType}\",\"status\":429}}");
        var sut = _mocker.CreateInstance<TwitterClient>();

        // Act
        var result = await sut.Send(_tweet);

        // Assert
        result.TweetSendStatus.Should().Be(TweetSendStatus.PaymentRequired);
        _storedRateLimit.Should().NotBeNull();
        _storedRateLimit!.UsageCappedUntilUtc.Should().Be(
            XApiRateLimitPolicy.UsageCapSkipUntilUtc(_time.GetUtcNow().UtcDateTime));
        _storedRateLimit.RateLimitResetUtc.Should().BeNull();
    }

    [Fact(DisplayName =
        "When LookUps says X is still rate-limited, then Send does not call the API and returns TooManyRequests, because the do-not-retry-before window must survive worker recycle.")]
    public async Task send_skips_while_rate_limit_window_active()
    {
        // Arrange
        _storedRateLimit = new XApiRateLimitState
        {
            RateLimitResetUtc = _time.GetUtcNow().UtcDateTime.AddMinutes(30)
        };
        var sut = _mocker.CreateInstance<TwitterClient>();

        // Act
        var result = await sut.Send(_tweet);

        // Assert
        result.TweetSendStatus.Should().Be(TweetSendStatus.TooManyRequests);
        _x.Requests.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "When LookUps says X is still usage-capped, then Send does not call the API and returns PaymentRequired, because Tweeter.StopsRun and the credits log line key off that status.")]
    public async Task send_skips_while_usage_cap_window_active()
    {
        // Arrange
        var now = _time.GetUtcNow().UtcDateTime;
        _storedRateLimit = new XApiRateLimitState
        {
            UsageCappedUntilUtc = now.AddDays(10),
            UpdatedUtc = now
        };
        var sut = _mocker.CreateInstance<TwitterClient>();

        // Act
        var result = await sut.Send(_tweet);

        // Assert
        result.TweetSendStatus.Should().Be(TweetSendStatus.PaymentRequired);
        _x.Requests.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "A 429 on GetTimelineSince persists x-rate-limit-reset into LookUps, because timeline reads used to ignore the reset header.")]
    public async Task timeline_persists_rate_limit_reset()
    {
        // Arrange
        var reset = _time.GetUtcNow().UtcDateTime.AddMinutes(12);
        _x.Respond(HttpStatusCode.TooManyRequests, "{\"title\":\"Too Many Requests\",\"status\":429}",
            new Dictionary<string, string>
            {
                ["x-rate-limit-reset"] = new DateTimeOffset(reset).ToUnixTimeSeconds().ToString()
            });
        var sut = _mocker.CreateInstance<TwitterClient>();

        // Act
        var result = await sut.GetTimelineSince(_time.GetUtcNow().AddDays(-1), null, null);

        // Assert
        result.State.Should().Be(GetTweetsState.TooManyRequests);
        _storedRateLimit.Should().NotBeNull();
        _storedRateLimit!.RateLimitResetUtc.Should().Be(reset);
    }

    [Fact(DisplayName =
        "A bare HTTP 402 on GetTimelineSince persists a usage-cap skip into LookUps and returns TooManyRequests, because empty-body credits-gone must not fall through to Other.")]
    public async Task timeline_bare_402_persists_usage_cap()
    {
        // Arrange
        _x.Respond(HttpStatusCode.PaymentRequired, string.Empty);
        var sut = _mocker.CreateInstance<TwitterClient>();

        // Act
        var result = await sut.GetTimelineSince(_time.GetUtcNow().AddDays(-1), null, null);

        // Assert
        result.State.Should().Be(GetTweetsState.TooManyRequests);
        _storedRateLimit.Should().NotBeNull();
        _storedRateLimit!.UsageCappedUntilUtc.Should().Be(
            XApiRateLimitPolicy.UsageCapSkipUntilUtc(_time.GetUtcNow().UtcDateTime));
        _storedRateLimit.RateLimitResetUtc.Should().BeNull();
    }

    [Fact(DisplayName =
        "A bare HTTP 402 on DeleteTweetById persists a usage-cap skip into LookUps and returns TooManyRequests, so later hourly runs skip X instead of retrying deletes.")]
    public async Task delete_bare_402_persists_usage_cap()
    {
        // Arrange
        var tweetId = _fixture.Create<long>().ToString();
        _x.Respond(HttpStatusCode.PaymentRequired, string.Empty);
        var sut = _mocker.CreateInstance<TwitterClient>();

        // Act
        var state = await sut.DeleteTweetById(tweetId);

        // Assert
        state.Should().Be(DeleteTweetState.TooManyRequests);
        _storedRateLimit.Should().NotBeNull();
        _storedRateLimit!.UsageCappedUntilUtc.Should().Be(
            XApiRateLimitPolicy.UsageCapSkipUntilUtc(_time.GetUtcNow().UtcDateTime));
        _x.Requests.Should().ContainSingle();
    }

    [Fact(DisplayName = "A non-JSON error body is a plain failure rather than an exception.")]
    public async Task non_json_error_is_failed()
    {
        // Arrange
        _x.Respond(HttpStatusCode.BadRequest, "<html>bad request</html>");
        var sut = _mocker.CreateInstance<TwitterClient>();

        // Act
        var result = await sut.Send(_tweet);

        // Assert
        result.TweetSendStatus.Should().Be(TweetSendStatus.Failed);
    }

    [Fact(DisplayName =
        "A timeline read since a release goes to the typed api.x.com client with start_time, end_time, max_results and an escaped pagination token, because un-tweet must follow the same auth as posting.")]
    public async Task timeline_since_uses_typed_client_query()
    {
        // Arrange
        var start = new DateTimeOffset(2026, 3, 1, 4, 5, 6, TimeSpan.Zero);
        var end = start.AddDays(2);
        var token = "page token/next";
        _x.Respond(HttpStatusCode.OK, "{\"data\":[],\"meta\":{}}");
        var sut = _mocker.CreateInstance<TwitterClient>();

        // Act
        var result = await sut.GetTimelineSince(start, end, token);

        // Assert
        result.State.Should().Be(GetTweetsState.Retrieved);
        _x.Requests.Should().ContainSingle();
        _x.Requests[0].Method.Should().Be(HttpMethod.Get);
        _x.Requests[0].Uri.Should().Be(new Uri(
            "https://api.x.com/2/users/" + _options.TwitterId +
            "/tweets?tweet.fields=entities&max_results=100" +
            "&start_time=2026-03-01T04%3A05%3A06Z" +
            "&end_time=2026-03-03T04%3A05%3A06Z" +
            "&pagination_token=" + Uri.EscapeDataString(token)));
    }

    [Fact(DisplayName =
        "Deleting a post by id uses DELETE /2/tweets/{id} on the typed client, so OAuth 2.0 signs the un-tweet the same way it signs a post.")]
    public async Task delete_by_id_uses_typed_client()
    {
        // Arrange
        var tweetId = _fixture.Create<long>().ToString();
        _x.Respond(HttpStatusCode.OK, "{\"data\":{\"deleted\":true}}");
        var sut = _mocker.CreateInstance<TwitterClient>();

        // Act
        var state = await sut.DeleteTweetById(tweetId);

        // Assert
        state.Should().Be(DeleteTweetState.Deleted);
        _x.Requests.Should().ContainSingle();
        _x.Requests[0].Method.Should().Be(HttpMethod.Delete);
        _x.Requests[0].Uri.Should().Be(new Uri($"https://api.x.com/2/tweets/{tweetId}"));
    }
}
