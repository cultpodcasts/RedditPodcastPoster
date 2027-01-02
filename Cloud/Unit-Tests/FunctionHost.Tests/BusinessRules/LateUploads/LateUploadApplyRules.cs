using System.Linq.Expressions;
using Api.Services.LateUploads;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.EntitySearchIndexer.Services;
using RedditPodcastPoster.EpisodeLookup.Extensions;
using RedditPodcastPoster.Episodes.Extensions;
using RedditPodcastPoster.Episodes.Merging;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.LateUploads;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.Subjects.Enrichers;
using RedditPodcastPoster.Subjects.Models;
using RedditPodcastPoster.UrlSubmission.Models;
using RedditPodcastPoster.UrlSubmission.Services;
using Xunit;

namespace FunctionHost.Tests.BusinessRules.LateUploads;

/// <summary>#2308: what each choice for a held late upload writes to the catalogue.</summary>
public class LateUploadApplyRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private readonly List<Episode> _stored = [];
    private readonly List<Episode> _saved = [];
    private readonly Podcast _podcast;
    private readonly Episode _upload;
    private readonly Episode _candidate;

    public LateUploadApplyRules()
    {
        _podcast = _fixture.CreatePodcast();
        _candidate = _fixture.CreateStoredEpisodeWithSpotifyOnly(_podcast);
        _upload = _fixture.CreateStoredEpisodeWithYouTubeOnly(_podcast);
        _stored.Add(_candidate);

        var services = new ServiceCollection();
        services.AddEpisodesDomain().AddEpisodeLookup();
        _mocker.Use(services.BuildServiceProvider().GetRequiredService<IEpisodePlatformMerger>());
        _mocker.GetMock<TimeProvider>().Setup(x => x.GetUtcNow()).Returns(DateTimeOffset.UtcNow);
        _mocker.GetMock<IPodcastRepository>().Setup(x => x.GetPodcast(_podcast.Id)).ReturnsAsync(() => _podcast);
        _mocker.GetMock<IEpisodeRepository>()
            .Setup(x => x.GetByPodcastId(_podcast.Id))
            .Returns(() => _stored.ToArray().ToAsyncEnumerable());
        _mocker.GetMock<IEpisodeRepository>()
            .Setup(x => x.Save(It.IsAny<Episode>()))
            .Callback((Episode x) => _saved.Add(x))
            .Returns(Task.CompletedTask);
        _mocker.GetMock<ISubjectEnricher>()
            .Setup(x => x.EnrichSubjects(It.IsAny<Episode>(), It.IsAny<SubjectEnrichmentOptions?>()))
            .ReturnsAsync(new EnrichSubjectsResult([], []));
    }

    private LateUploadHold Hold(LateUploadChoice choice) => new()
    {
        Id = _upload.Id,
        PodcastId = _podcast.Id,
        Upload = _upload,
        Decision = new LateUploadDecision
        {
            Choice = choice,
            EpisodeId = choice == LateUploadChoice.SameEpisode ? _candidate.Id : null
        }
    };

    private Task<string?> Apply(LateUploadHold hold) =>
        _mocker.CreateInstance<LateUploadApplier>().ApplyAsync(hold, CancellationToken.None);

    [Fact(DisplayName = "Do not add writes nothing to the catalogue.")]
    public async Task do_not_add_writes_nothing()
    {
        // Arrange
        var hold = Hold(LateUploadChoice.DoNotAdd);

        // Act
        var refusal = await Apply(hold);

        // Assert
        refusal.Should().BeNull();
        _saved.Should().BeEmpty();
        _mocker.GetMock<IPodcastRepository>().Verify(x => x.Save(It.IsAny<Podcast>()), Times.Never);
    }

    [Theory(DisplayName =
        "Do not add is refused when the upload is already in the catalogue, under the hold id or by its platform id.")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task do_not_add_is_refused_when_already_stored(bool underHoldId)
    {
        // Arrange
        var other = underHoldId ? _upload : _fixture.CreateStoredEpisode(_podcast);
        EpisodeServicePresence.SetYouTubeIdentity(other, EpisodeServicePresence.YouTubeEpisodeId(_upload));
        _stored.Add(other);

        // Act
        var refusal = await Apply(Hold(LateUploadChoice.DoNotAdd));

        // Assert
        refusal.Should().Contain(other.Id.ToString());
    }

    [Theory(DisplayName = "A failure once the episode is being written is reported as a possible catalogue write.")]
    [InlineData(LateUploadChoice.SameEpisode)]
    [InlineData(LateUploadChoice.NewEpisode)]
    public async Task failure_from_the_write_on_is_marked(LateUploadChoice choice)
    {
        // Arrange
        _mocker.GetMock<IEpisodeRepository>()
            .Setup(x => x.Save(It.IsAny<Episode>()))
            .ThrowsAsync(new InvalidOperationException());

        // Act
        var apply = () => Apply(Hold(choice));

        // Assert
        await apply.Should().ThrowAsync<LateUploadWriteException>();
    }

    [Fact(DisplayName =
        "Finishing a new episode that is already stored moves the podcast's latest release forward to it.")]
    public async Task retry_moves_latest_release_forward()
    {
        // Arrange
        _podcast.LatestReleased = null;
        _stored.Add(_upload);

        // Act
        await Apply(Hold(LateUploadChoice.NewEpisode));

        // Assert
        _podcast.LatestReleased.Should().Be(_upload.ReleaseUtc);
        _mocker.GetMock<IPodcastRepository>().Verify(x => x.Save(_podcast), Times.Once);
    }

    [Fact(DisplayName =
        "New episode adds the upload under the hold id, stamped as created, under its podcast, and indexes it for search.")]
    public async Task new_episode_adds_the_upload()
    {
        // Arrange
        var hold = Hold(LateUploadChoice.NewEpisode);

        // Act
        var refusal = await Apply(hold);

        // Assert
        refusal.Should().BeNull();
        var added = _saved.Should().ContainSingle().Subject;
        added.Id.Should().Be(hold.Id);
        added.PodcastId.Should().Be(_podcast.Id);
        added.PodcastName.Should().Be(_podcast.Name);
        added.Created.Should().NotBeNull();
        _mocker.GetMock<IEpisodeSearchIndexerService>()
            .Verify(x => x.IndexEpisode(_podcast, added, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact(DisplayName = "Applying new episode a second time does not write the episode again.")]
    public async Task new_episode_is_idempotent()
    {
        // Arrange
        var hold = Hold(LateUploadChoice.NewEpisode);
        _stored.Add(_upload);

        // Act
        var refusal = await Apply(hold);

        // Assert
        refusal.Should().BeNull();
        _saved.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "Same episode gives the chosen episode the upload's video and keeps its title, without adding an episode.")]
    public async Task same_episode_enriches_the_candidate()
    {
        // Arrange
        var title = _candidate.Title;

        // Act
        var refusal = await Apply(Hold(LateUploadChoice.SameEpisode));

        // Assert
        refusal.Should().BeNull();
        var saved = _saved.Should().ContainSingle().Subject;
        saved.Id.Should().Be(_candidate.Id);
        saved.Title.Should().Be(title);
        EpisodeServicePresence.YouTubeEpisodeId(saved).Should().Be(EpisodeServicePresence.YouTubeEpisodeId(_upload));
    }

    [Theory(DisplayName =
        "An upload that is already on another episode (added by hand while it waited) is not added or attached again.")]
    [InlineData(LateUploadChoice.NewEpisode)]
    [InlineData(LateUploadChoice.SameEpisode)]
    public async Task upload_already_stored_is_refused(LateUploadChoice choice)
    {
        // Arrange
        var other = _fixture.CreateStoredEpisode(_podcast);
        EpisodeServicePresence.SetYouTubeIdentity(other, EpisodeServicePresence.YouTubeEpisodeId(_upload));
        _stored.Add(other);

        // Act
        var refusal = await Apply(Hold(choice));

        // Assert
        refusal.Should().Contain(other.Id.ToString());
        _saved.Should().BeEmpty();
    }

    [Fact(DisplayName = "An upload that is now a film, TV episode or news report is not added as a podcast episode.")]
    public async Task upload_owned_elsewhere_is_refused()
    {
        // Arrange
        _mocker.GetMock<ICatalogueOwnershipGuard>()
            .Setup(x => x.FindOwner(It.IsAny<Uri>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(_fixture.Create<CatalogueServiceUrlOwner>());

        // Act
        var refusal = await Apply(Hold(LateUploadChoice.NewEpisode));

        // Assert
        refusal.Should().NotBeNull();
        _saved.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "Same episode is refused when the chosen episode already holds a different video, so the upload is not dropped silently.")]
    public async Task different_video_on_the_candidate_is_refused()
    {
        // Arrange
        EpisodeServicePresence.SetYouTubeIdentity(_candidate, _fixture.CreateYouTubeId());

        // Act
        var refusal = await Apply(Hold(LateUploadChoice.SameEpisode));

        // Assert
        refusal.Should().NotBeNull();
        _saved.Should().BeEmpty();
    }

    [Fact(DisplayName = "Same episode is refused when the chosen episode no longer exists.")]
    public async Task missing_candidate_is_refused()
    {
        // Arrange
        _stored.Clear();

        // Act
        var refusal = await Apply(Hold(LateUploadChoice.SameEpisode));

        // Assert
        refusal.Should().NotBeNull();
        _saved.Should().BeEmpty();
    }
}
