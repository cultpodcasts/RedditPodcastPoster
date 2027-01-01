using System.Net;
using System.Text.Json;
using Api.Handlers;
using Api.Handlers.Episodes;
using Api.Models;
using Api.Services.Episodes;
using AutoFixture;
using FluentAssertions;
using FunctionHost.Tests.Api;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Auth0.Models;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.ContentKinds;
using Xunit;
using Episode = RedditPodcastPoster.Models.Episodes.Episode;
using Podcast = RedditPodcastPoster.Models.Podcasts.Podcast;

namespace FunctionHost.Tests.BusinessRules.AgentProposals;

/// <summary>What the episode read for edit proposals answers (cultpodcasts/Api#569).</summary>
public class EpisodeEditFieldsReadRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private readonly Podcast _podcast;
    private readonly Episode _episode;
    private EpisodeGetResult _result;

    public EpisodeEditFieldsReadRules()
    {
        _podcast = _fixture.CreatePodcast();
        _episode = _fixture.CreateStoredEpisode(_podcast, e =>
        {
            e.Title = $"  {_fixture.CreateTitle().ToUpperInvariant()} #{_fixture.Create<int>()}  ";
            e.Description = $"  {_fixture.Create<string>()}\n\n{_fixture.Create<string>()}  ";
            e.Subjects = _fixture.Create<List<string>>();
            e.SearchTerms = _fixture.Create<string>();
        });
        _result = Found(ContentKind.Episode);
        _mocker.GetMock<IEpisodeGetService>()
            .Setup(x => x.GetAsync(It.IsAny<PodcastEpisodeRequestWrapper>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => _result);
    }

    [Fact(DisplayName =
        "The read for proposals answers the ids, podcast name, content kind and the proposable fields, with the title " +
        "and description exactly as stored, and nothing else of the episode.")]
    public async Task answers_only_the_proposable_fields_as_stored()
    {
        // Arrange
        _episode.Ignored = true;

        // Act
        var (status, body) = await Read();

        // Assert
        status.Should().Be(HttpStatusCode.OK);
        body.EnumerateObject().Select(x => x.Name).Should().BeEquivalentTo(
            "id", "podcastId", "podcastName", "contentKind", "title", "description", "subjects", "searchTerms",
            "ignored", "removed");
        body.GetProperty("id").GetGuid().Should().Be(_episode.Id);
        body.GetProperty("podcastId").GetGuid().Should().Be(_podcast.Id);
        body.GetProperty("podcastName").GetString().Should().Be(_podcast.Name);
        body.GetProperty("title").GetString().Should().Be(_episode.Title);
        body.GetProperty("description").GetString().Should().Be(_episode.Description);
        body.GetProperty("subjects").EnumerateArray().Select(x => x.GetString()).Should().Equal(_episode.Subjects);
        body.GetProperty("searchTerms").GetString().Should().Be(_episode.SearchTerms);
        body.GetProperty("ignored").GetBoolean().Should().BeTrue();
        body.GetProperty("removed").GetBoolean().Should().BeFalse();
    }

    [Theory(DisplayName =
        "The read for proposals names the content kind, so that an item that is not a podcast episode can be refused " +
        "a proposal.")]
    [InlineData(ContentKind.Episode, "Episode")]
    [InlineData(ContentKind.NewsReport, "NewsReport")]
    [InlineData(ContentKind.TvShowEpisode, "TvShowEpisode")]
    [InlineData(ContentKind.Film, "Film")]
    public async Task names_the_content_kind(ContentKind kind, string expected)
    {
        // Arrange
        _result = Found(kind);

        // Act
        var (_, body) = await Read();

        // Assert
        body.GetProperty("contentKind").GetString().Should().Be(expected);
    }

    [Fact(DisplayName = "A removed episode is read for proposals as removed, so that it can be proposed for restoring.")]
    public async Task removed_episode_is_read_as_removed()
    {
        // Arrange
        _episode.Removed = true;

        // Act
        var (status, body) = await Read();

        // Assert
        status.Should().Be(HttpStatusCode.OK);
        body.GetProperty("removed").GetBoolean().Should().BeTrue();
    }

    [Theory(DisplayName = "When the episode cannot be read, the read for proposals answers the same status as the " +
                          "full episode read and no episode fields.")]
    [InlineData(EpisodeGetStatus.EpisodeNotFound, HttpStatusCode.NotFound)]
    [InlineData(EpisodeGetStatus.PodcastNotFound, HttpStatusCode.NotFound)]
    [InlineData(EpisodeGetStatus.Failed, HttpStatusCode.InternalServerError)]
    public async Task unreadable_episode_answers_no_fields(EpisodeGetStatus getStatus, HttpStatusCode expected)
    {
        // Arrange
        _result = new EpisodeGetResult(getStatus);

        // Act
        var (status, body) = await Read();

        // Assert
        status.Should().Be(expected);
        body.TryGetProperty("title", out _).Should().BeFalse();
    }

    private EpisodeGetResult Found(ContentKind kind) =>
        new(EpisodeGetStatus.Ok, _episode, _podcast, [],
            new PlayableKind(kind, _podcast.Id, _podcast.Name, _fixture.Create<string>(), _fixture.Create<string>()));

    private async Task<(HttpStatusCode Status, JsonElement Body)> Read()
    {
        var handler = _mocker.CreateInstance<GetEpisodeHandler>();
        var (request, _) = HttpTestHelpers.CreateRequestResponse("GET");
        var response = await handler.HandleEditFields(
            new HandlerContext(request.Object, new ClientPrincipal()),
            new PodcastEpisodeRequestWrapper(_podcast.Id, _episode.Id),
            CancellationToken.None);
        response.Body.Position = 0;
        using var body = await JsonDocument.ParseAsync(response.Body);
        return (response.StatusCode, body.RootElement.Clone());
    }
}
