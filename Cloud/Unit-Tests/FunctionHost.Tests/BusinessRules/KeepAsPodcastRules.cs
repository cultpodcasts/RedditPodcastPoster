using System.Net;
using System.Text.Json;
using Api.Configuration;
using Api.Factories;
using Api.Handlers;
using Api.Handlers.Episodes;
using Api.Models;
using Api.Services.Episodes;
using Azure.Diagnostics;
using FluentAssertions;
using Microsoft.Azure.Functions.Worker.Http;
using Microsoft.Extensions.Options;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Auth0.Models;
using RedditPodcastPoster.Episodes.TestSupport.Fakes;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Episodes;
using FunctionHost.Tests.Api;
using Xunit;

namespace FunctionHost.Tests.BusinessRules;

public class KeepAsPodcastRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private readonly InMemoryEpisodeRepository _episodes = new() {Partitioned = true};

    private Episode Stored(bool keep)
    {
        var episode = _fixture.CreateStoredEpisode(_fixture.CreatePodcast(), e => e.KeepAsPodcast = keep);
        _episodes.Seed(episode);
        return episode;
    }

    private EpisodeKeepAsPodcastService Service() => new(_episodes);

    [Theory(DisplayName = "A curator can set and clear 'keep as podcast' on an existing episode.")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task sets_and_clears(bool keep)
    {
        // Arrange
        var episode = Stored(!keep);

        // Act
        var status = await Service().SetAsync(episode.PodcastId, episode.Id, keep);

        // Assert
        status.Should().Be(EpisodeKeepAsPodcastStatus.Accepted);
        (await _episodes.GetEpisode(episode.PodcastId, episode.Id))!.KeepAsPodcast.Should().Be(keep);
    }

    [Fact(DisplayName = "Setting an answer the episode already holds writes nothing.")]
    public async Task unchanged_answer_writes_nothing()
    {
        // Arrange
        var episode = Stored(true);

        // Act
        await Service().SetAsync(episode.PodcastId, episode.Id, true);

        // Assert
        _episodes.Replaces.Should().BeEmpty();
    }

    [Fact(DisplayName = "An episode that does not exist is not found.")]
    public async Task missing_episode_is_not_found()
    {
        // Act
        var status = await Service().SetAsync(_fixture.CreateGuid(), _fixture.CreateGuid(), true);

        // Assert
        status.Should().Be(EpisodeKeepAsPodcastStatus.NotFound);
    }

    [Fact(DisplayName = "An episode changed while it is being answered is read again rather than overwritten.")]
    public async Task retries_after_a_concurrent_change()
    {
        // Arrange
        var episode = Stored(false);
        _episodes.FailNextReplace = true;

        // Act
        var status = await Service().SetAsync(episode.PodcastId, episode.Id, true);

        // Assert
        status.Should().Be(EpisodeKeepAsPodcastStatus.Accepted);
        (await _episodes.GetEpisode(episode.PodcastId, episode.Id))!.KeepAsPodcast.Should().BeTrue();
    }

    [Theory(DisplayName = "The answer is stored as 'keepAsPodcast' and left off the document while it is false.")]
    [InlineData(true)]
    [InlineData(false)]
    public void stored_shape(bool keep)
    {
        // Arrange
        var episode = _fixture.CreateStoredEpisode(_fixture.CreatePodcast(), e => e.KeepAsPodcast = keep);

        // Act
        var document = JsonSerializer.SerializeToElement(episode);

        // Assert
        document.TryGetProperty("keepAsPodcast", out _).Should().Be(keep);
    }

    [Fact(DisplayName = "The command answers an empty 202.")]
    public async Task command_acknowledges()
    {
        // Arrange
        var episode = Stored(false);
        _mocker.Use<IEpisodeKeepAsPodcastService>(Service());
        var context = _mocker.GetMock<IHandlerContext>();

        // Act
        await _mocker.CreateInstance<KeepAsPodcastHandler>().Handle(
            context.Object, new KeepAsPodcastCommand(episode.PodcastId, episode.Id, true), CancellationToken.None);

        // Assert
        context.Verify(x => x.Accepted(), Times.Once);
        context.Verify(x => x.Accepted(It.IsAny<object>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory(DisplayName = "INTEGRITY: answering 'keep as podcast' needs curate permission.")]
    [InlineData("submit", 0)]
    [InlineData("curate", 2)]
    public async Task routes_require_curate(string permission, int handled)
    {
        // Arrange
        _mocker.Use(Options.Create(new HostingOptions {TestMode = false, UserRoles = []}));
        _mocker.GetMock<IClientPrincipalFactory>()
            .Setup(f => f.CreateAsync(It.IsAny<HttpRequestData>()))
            .ReturnsAsync(new ClientPrincipal
            {
                Claims = [new ClientPrincipalClaim {Type = "permissions", Value = permission}]
            });
        _mocker.GetMock<IMemoryProbeOrchestrator>()
            .Setup(m => m.Start(It.IsAny<string>()))
            .Returns(Mock.Of<IMemoryProbeScope>());
        _mocker.GetMock<IKeepAsPodcastHandler>()
            .Setup(h => h.Handle(It.IsAny<IHandlerContext>(), It.IsAny<KeepAsPodcastCommand>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync((IHandlerContext ctx, KeepAsPodcastCommand _, CancellationToken _) => ctx.Accepted());
        var sut = _mocker.CreateInstance<global::Api.Controllers.KeepAsPodcastController>();
        var (req, _) = HttpTestHelpers.CreateRequestResponse("PUT");

        // Act
        await sut.Set(req.Object, _fixture.CreateGuid(), _fixture.CreateGuid(), CancellationToken.None);
        await sut.Clear(HttpTestHelpers.CreateRequestResponse("DELETE").Item1.Object, _fixture.CreateGuid(), _fixture.CreateGuid(), CancellationToken.None);

        // Assert
        _mocker.GetMock<IKeepAsPodcastHandler>().Verify(
            h => h.Handle(It.IsAny<IHandlerContext>(), It.IsAny<KeepAsPodcastCommand>(),
                It.IsAny<CancellationToken>()),
            Times.Exactly(handled));
    }
}
