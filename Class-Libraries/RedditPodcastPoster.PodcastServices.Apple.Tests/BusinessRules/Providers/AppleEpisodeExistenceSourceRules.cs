using System.Net;
using System.Text;
using FluentAssertions;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.DependencyInjection;
using RedditPodcastPoster.EpisodeLookup.Existence;
using RedditPodcastPoster.PodcastServices.Apple.Resolvers;

namespace RedditPodcastPoster.PodcastServices.Apple.Tests.BusinessRules.Providers;

/// <summary>#1935: Apple's direct fetch, read as "does this episode still exist".</summary>
public class AppleEpisodeExistenceSourceRules
{
    private readonly AutoMocker _mocker = new();
    private readonly List<Uri> _requested = [];
    private readonly long _id = Random.Shared.NextInt64(1_000_000, long.MaxValue);

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken) => Task.FromResult(answer(request));
    }

    private Task<CatalogueExistenceResult> Exists(Func<HttpResponseMessage> answer)
    {
        var client = new HttpClient(new Handler(request =>
        {
            _requested.Add(request.RequestUri!);
            return answer();
        })) { BaseAddress = new Uri("https://apple.example/") };
        _mocker.GetMock<IAsyncInstance<HttpClient>>()
            .Setup(x => x.GetAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(client);
        return _mocker.CreateInstance<AppleEpisodeExistenceSource>()
            .Exists(_id.ToString(), CancellationToken.None);
    }

    private static HttpResponseMessage Json(string body) =>
        new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    [Fact(DisplayName = "An episode Apple returns is found, after one request for that id.")]
    public async Task returned_episode_is_found()
    {
        // Arrange
        var body = $$"""{"data":[{"id":"{{_id}}","type":"podcast-episodes"}]}""";

        // Act
        var result = await Exists(() => Json(body));

        // Assert
        result.State.Should().Be(CatalogueExistence.Found);
        _requested.Should().ContainSingle().Which.AbsolutePath.Should().EndWith($"/podcast-episodes/{_id}");
    }

    [Fact(DisplayName = "An id Apple answers 404 is not-found.")]
    public async Task status_404_is_not_found()
    {
        // Arrange
        const HttpStatusCode status = HttpStatusCode.NotFound;

        // Act
        var result = await Exists(() => new HttpResponseMessage(status));

        // Assert
        result.State.Should().Be(CatalogueExistence.NotFound);
    }

    [Fact(DisplayName = "An id the US storefront does not have but the GB storefront does is found, not removed.")]
    public async Task a_gb_only_episode_is_found()
    {
        // Arrange
        var body = $$"""{"data":[{"id":"{{_id}}","type":"podcast-episodes"}]}""";

        // Act
        var result = await Exists(() => _requested.Count == 1 ? new HttpResponseMessage(HttpStatusCode.NotFound) : Json(body));

        // Assert
        result.State.Should().Be(CatalogueExistence.Found);
        _requested.Last().AbsolutePath.Should().Contain("/catalog/gb/");
    }

    [Theory(DisplayName = "Any other refusal is an error, never not-found; too many requests is rate limited.")]
    [InlineData(HttpStatusCode.Unauthorized, CatalogueExistence.Error)]
    [InlineData(HttpStatusCode.InternalServerError, CatalogueExistence.Error)]
    [InlineData(HttpStatusCode.TooManyRequests, CatalogueExistence.RateLimited)]
    public async Task other_statuses_are_not_evidence(HttpStatusCode status, CatalogueExistence expected)
    {
        // Arrange
        HttpResponseMessage Answer() => new(status);

        // Act
        var result = await Exists(Answer);

        // Assert
        result.State.Should().Be(expected);
    }

    [Theory(DisplayName = "An answer that holds no episode or cannot be read is an error, never not-found.")]
    [InlineData("""{"data":[]}""")]
    [InlineData("<html></html>")]
    public async Task empty_or_unreadable_answer_is_an_error(string body)
    {
        // Arrange
        HttpResponseMessage Answer() => Json(body);

        // Act
        var result = await Exists(Answer);

        // Assert
        result.State.Should().Be(CatalogueExistence.Error);
    }
}
