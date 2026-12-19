using FluentAssertions;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.ContentKinds;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.StagedSubmissions;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.People.Enrichers;
using RedditPodcastPoster.People.Models;
using RedditPodcastPoster.Subjects.Enrichers;
using RedditPodcastPoster.Subjects.Models;
using RedditPodcastPoster.UrlSubmission.Categorisation;
using RedditPodcastPoster.UrlSubmission.Enrichers;
using RedditPodcastPoster.UrlSubmission.Factories;
using RedditPodcastPoster.UrlSubmission.Languages;
using RedditPodcastPoster.UrlSubmission.Models;
using RedditPodcastPoster.PodcastServices.Abstractions.Models;
using RedditPodcastPoster.UrlSubmission.Processors;
using RedditPodcastPoster.UrlSubmission.Staging;
using RedditPodcastPoster.UrlSubmission.Submitters;
using Xunit;

namespace RedditPodcastPoster.UrlSubmission.Tests.BusinessRules.UrlSubmission;

/// <summary>
/// Policy (Jon, 18 Dec 2026, #1892; YouTube-only 19 Dec 2026, #1910): submit and staged commit never create a
/// YouTube-sourced episode whose title carries the 📱 mobile-version indicator; Spotify / Apple items are unaffected. The refusal is a rejected result (400 on submit-url, a 422 Rejected outcome on a staged
/// commit, a refusal message on a discovery submit) and writes nothing.
/// </summary>
public class MobileVersionSubmitRefusalRules
{
    private const string Phone = "\U0001F4F1";
    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();

    private CategorisedItem YouTubeItem(string title, Podcast? podcast, IEnumerable<Episode>? stored = null, Episode? matching = null) =>
        new(
            podcast,
            stored ?? [],
            matching,
            null,
            null,
            new CategorisedYouTubeItem(
                "channel", _fixture.CreateYouTubeId(), "Show", "Show description", "Publisher",
                title, "Episode description", DateTime.UtcNow.AddDays(-1), TimeSpan.FromMinutes(30),
                null, false, null, null),
            null,
            Service.YouTube);

    private CategorisedItem SpotifyItem(string title, Podcast? podcast, bool withYouTube = false, string? youTubeTitle = null) =>
        new(
            podcast,
            [],
            null,
            new CategorisedSpotifyItem(
                _fixture.CreateSpotifyId(), _fixture.CreateSpotifyId(), "Show", "Show description", "Publisher",
                title, "Episode description", DateTime.UtcNow.AddDays(-1), TimeSpan.FromMinutes(30),
                null, false, null),
            null,
            withYouTube
                ? new CategorisedYouTubeItem(
                    "channel", _fixture.CreateYouTubeId(), "Show", "Show description", "Publisher",
                    youTubeTitle ?? title, "Episode description", DateTime.UtcNow.AddDays(-1), TimeSpan.FromMinutes(30),
                    null, false, null, null)
                : null,
            null,
            Service.Spotify);

    private CategorisedItem AppleItem(string title, Podcast? podcast) =>
        new(
            podcast,
            [],
            null,
            null,
            new CategorisedAppleItem(
                _fixture.CreateAppleId(), _fixture.CreateAppleId(), "Show", "Show description", "Publisher",
                title, "Episode description", DateTime.UtcNow.AddDays(-1), TimeSpan.FromMinutes(30),
                null, false, null),
            null,
            null,
            Service.Apple);

    private void ArrangeCreatePathMocks(Podcast podcast)
    {
        _mocker.GetMock<ISubjectEnricher>()
            .Setup(x => x.EnrichSubjects(It.IsAny<Episode>(), It.IsAny<SubjectEnrichmentOptions?>()))
            .ReturnsAsync(new EnrichSubjectsResult([], []));
        _mocker.GetMock<IEpisodeGuestEnricher>()
            .Setup(x => x.EnrichGuests(It.IsAny<Episode>(), It.IsAny<GuestEnrichmentOptions?>()))
            .ReturnsAsync(new EnrichGuestsResult([], []));
        _mocker.GetMock<IEpisodeFactory>()
            .Setup(x => x.CreateEpisode(It.IsAny<CategorisedItem>()))
            .Returns(() => _fixture.CreateYouTubeCatalogueEpisode());
        _mocker.GetMock<IEpisodeEnricher>()
            .Setup(x => x.ApplyResolvedPodcastServiceProperties(It.IsAny<Podcast>(), It.IsAny<CategorisedItem>(), It.IsAny<Episode?>()))
            .Returns(new ApplyResolvePodcastServicePropertiesResponse(
                SubmitResultState.None, SubmitResultState.None, SubmitEpisodeDetails.FromEpisode(_fixture.CreateYouTubeCatalogueEpisode(), [], [], [])));
    }

    [Theory(DisplayName =
        "Submitting a URL whose title carries the 📱 indicator (trailing, leading or mid-title) to an existing podcast with no stored match " +
        "is refused with a message, and no episode is created or applied (nothing is written).")]
    [InlineData("The Right Wing War on Christmas 📱")]
    [InlineData("📱 The Right Wing War on Christmas")]
    [InlineData("The Right Wing 📱 War on Christmas")]
    public async Task mobile_title_is_refused_on_the_create_path_for_an_existing_podcast(string title)
    {
        // Arrange
        var podcast = _fixture.CreateYouTubeReleaseAuthorityPodcastWithNegativeDelay();
        ArrangeCreatePathMocks(podcast);
        var sut = _mocker.CreateInstance<PodcastProcessor>();

        // Act
        var result = await sut.AddEpisodeToExistingPodcast(YouTubeItem(title, podcast));

        // Assert
        result.Rejected.Should().BeTrue();
        result.RejectionMessage.Should().Contain(Phone);
        result.Episode.Should().BeNull();
        result.EpisodeResult.Should().Be(SubmitResultState.None);
        _mocker.GetMock<IEpisodeFactory>().Verify(x => x.CreateEpisode(It.IsAny<CategorisedItem>()), Times.Never);
        _mocker.GetMock<IEpisodeEnricher>().Verify(
            x => x.ApplyResolvedPodcastServiceProperties(It.IsAny<Podcast>(), It.IsAny<CategorisedItem>(), It.IsAny<Episode?>()),
            Times.Never);
    }

    [Fact(DisplayName =
        "Submitting a Spotify-sourced item whose title carries 📱 (no YouTube item) to an existing podcast is NOT refused: the episode is created as normal, because the mobile-version rule is YouTube-only.")]
    public async Task spotify_mobile_title_is_created()
    {
        // Arrange
        var podcast = _fixture.CreateYouTubeReleaseAuthorityPodcastWithNegativeDelay();
        ArrangeCreatePathMocks(podcast);
        var sut = _mocker.CreateInstance<PodcastProcessor>();

        // Act
        var result = await sut.AddEpisodeToExistingPodcast(SpotifyItem($"Episode {Phone}", podcast));

        // Assert
        result.Rejected.Should().BeFalse();
        result.EpisodeResult.Should().Be(SubmitResultState.Created);
        _mocker.GetMock<IEpisodeFactory>().Verify(x => x.CreateEpisode(It.IsAny<CategorisedItem>()), Times.Once);
    }

    [Fact(DisplayName =
        "Submitting an Apple-sourced item whose title carries 📱 (no YouTube item) to an existing podcast is NOT refused: the episode is created as normal.")]
    public async Task apple_mobile_title_is_created()
    {
        // Arrange
        var podcast = _fixture.CreateYouTubeReleaseAuthorityPodcastWithNegativeDelay();
        ArrangeCreatePathMocks(podcast);
        var sut = _mocker.CreateInstance<PodcastProcessor>();

        // Act
        var result = await sut.AddEpisodeToExistingPodcast(AppleItem($"Episode {Phone}", podcast));

        // Assert
        result.Rejected.Should().BeFalse();
        result.EpisodeResult.Should().Be(SubmitResultState.Created);
    }

    [Fact(DisplayName =
        "A Spotify-authority item that also carries a resolved YouTube item and a 📱 title is YouTube-sourced, so the create is refused.")]
    public async Task mixed_youtube_and_spotify_mobile_title_is_refused()
    {
        // Arrange
        var podcast = _fixture.CreateYouTubeReleaseAuthorityPodcastWithNegativeDelay();
        ArrangeCreatePathMocks(podcast);
        var sut = _mocker.CreateInstance<PodcastProcessor>();

        // Act
        var result = await sut.AddEpisodeToExistingPodcast(SpotifyItem($"Episode {Phone}", podcast, withYouTube: true));

        // Assert
        result.Rejected.Should().BeTrue();
        _mocker.GetMock<IEpisodeFactory>().Verify(x => x.CreateEpisode(It.IsAny<CategorisedItem>()), Times.Never);
    }

    [Fact(DisplayName =
        "A Spotify-authority item with a 📱 Spotify title but a plain resolved YouTube title is created as normal: the rule tests the YouTube item's own title.")]
    public async Task spotify_mobile_title_with_plain_youtube_title_is_created()
    {
        // Arrange
        var podcast = _fixture.CreateYouTubeReleaseAuthorityPodcastWithNegativeDelay();
        ArrangeCreatePathMocks(podcast);
        var sut = _mocker.CreateInstance<PodcastProcessor>();

        // Act
        var result = await sut.AddEpisodeToExistingPodcast(
            SpotifyItem($"Episode {Phone}", podcast, withYouTube: true, youTubeTitle: "Episode"));

        // Assert
        result.Rejected.Should().BeFalse();
        result.EpisodeResult.Should().Be(SubmitResultState.Created);
    }

    [Fact(DisplayName =
        "A Spotify-authority item with a plain Spotify title but a 📱 resolved YouTube title is refused: the YouTube upload is the mobile version.")]
    public async Task plain_spotify_title_with_mobile_youtube_title_is_refused()
    {
        // Arrange
        var podcast = _fixture.CreateYouTubeReleaseAuthorityPodcastWithNegativeDelay();
        ArrangeCreatePathMocks(podcast);
        var sut = _mocker.CreateInstance<PodcastProcessor>();

        // Act
        var result = await sut.AddEpisodeToExistingPodcast(
            SpotifyItem("Episode", podcast, withYouTube: true, youTubeTitle: $"Episode {Phone}"));

        // Assert
        result.Rejected.Should().BeTrue();
        _mocker.GetMock<IEpisodeFactory>().Verify(x => x.CreateEpisode(It.IsAny<CategorisedItem>()), Times.Never);
    }

    [Fact(DisplayName =
        "A 📱 Spotify-sourced title that would create a new podcast is not refused by the mobile-version rule: the podcast and episode are created.")]
    public async Task spotify_mobile_title_creates_a_new_podcast()
    {
        // Arrange
        var newEpisode = _fixture.CreateYouTubeCatalogueEpisode();
        _mocker.GetMock<IPodcastAndEpisodeFactory>()
            .Setup(x => x.CreatePodcastWithEpisode(It.IsAny<CategorisedItem>(), It.IsAny<string?>(), It.IsAny<string?>()))
            .ReturnsAsync(new CreatePodcastWithEpisodeResponse(
                _fixture.CreateYouTubeReleaseAuthorityPodcastWithNegativeDelay(),
                newEpisode,
                SubmitEpisodeDetails.FromEpisode(newEpisode, [], [], [])));
        var sut = _mocker.CreateInstance<CategorisedItemProcessor>();

        // Act
        var result = await sut.ProcessCategorisedItem(
            SpotifyItem($"A new show episode {Phone}", podcast: null),
            new SubmitOptions(null, MatchOtherServices: true, CreatePodcast: true, PersistToDatabase: true));

        // Assert
        result.Rejected.Should().BeFalse();
        _mocker.GetMock<IPodcastAndEpisodeFactory>().Verify(
            x => x.CreatePodcastWithEpisode(It.IsAny<CategorisedItem>(), It.IsAny<string?>(), It.IsAny<string?>()), Times.Once);
    }

    [Fact(DisplayName =
        "When the podcast already holds the plain-titled twin of a 📱 upload, the refusal names that twin (its title and id).")]
    public async Task refusal_names_the_plain_twin_when_one_is_stored()
    {
        // Arrange
        var podcast = _fixture.CreateYouTubeReleaseAuthorityPodcastWithNegativeDelay();
        ArrangeCreatePathMocks(podcast);
        var twin = _fixture.CreateYouTubeCatalogueEpisode(b => b.WithTitle("The Right Wing War on Christmas"));
        var sut = _mocker.CreateInstance<PodcastProcessor>();

        // Act
        var result = await sut.AddEpisodeToExistingPodcast(
            YouTubeItem($"The Right Wing War on Christmas {Phone}", podcast, [twin]));

        // Assert
        result.Rejected.Should().BeTrue();
        result.RejectionMessage.Should().Contain(twin.Id.ToString()).And.Contain("The Right Wing War on Christmas'");
    }

    [Fact(DisplayName =
        "A title without the 📱 indicator is unaffected by the mobile-version rule: the episode is created as before.")]
    public async Task plain_title_is_not_refused()
    {
        // Arrange
        var podcast = _fixture.CreateYouTubeReleaseAuthorityPodcastWithNegativeDelay();
        ArrangeCreatePathMocks(podcast);
        var sut = _mocker.CreateInstance<PodcastProcessor>();

        // Act
        var result = await sut.AddEpisodeToExistingPodcast(YouTubeItem("The Right Wing War on Christmas", podcast));

        // Assert
        result.Rejected.Should().BeFalse();
        result.EpisodeResult.Should().Be(SubmitResultState.Created);
        _mocker.GetMock<IEpisodeFactory>().Verify(x => x.CreateEpisode(It.IsAny<CategorisedItem>()), Times.Once);
    }

    [Fact(DisplayName =
        "A submit that matches an already-stored episode whose title carries 📱 is not refused (the rule applies only to the create path), so the stored episode is untouched by the rule.")]
    public async Task matched_stored_mobile_titled_episode_is_not_refused()
    {
        // Arrange
        var podcast = _fixture.CreateYouTubeReleaseAuthorityPodcastWithNegativeDelay();
        ArrangeCreatePathMocks(podcast);
        var stored = _fixture.CreateYouTubeCatalogueEpisode(b => b.WithTitle($"Stream {Phone}"));
        var sut = _mocker.CreateInstance<PodcastProcessor>();

        // Act
        var result = await sut.AddEpisodeToExistingPodcast(
            YouTubeItem($"Stream {Phone}", podcast, [stored], matching: stored));

        // Assert
        result.Rejected.Should().BeFalse();
        result.Episode.Should().BeSameAs(stored);
        _mocker.GetMock<IEpisodeFactory>().Verify(x => x.CreateEpisode(It.IsAny<CategorisedItem>()), Times.Never);
    }

    [Fact(DisplayName =
        "A 📱 title that would create a new podcast is refused: no podcast or episode is created and nothing is saved.")]
    public async Task mobile_title_does_not_create_a_new_podcast()
    {
        // Arrange
        var sut = _mocker.CreateInstance<CategorisedItemProcessor>();

        // Act
        var result = await sut.ProcessCategorisedItem(
            YouTubeItem($"A new show episode {Phone}", podcast: null),
            new SubmitOptions(null, MatchOtherServices: true, CreatePodcast: true, PersistToDatabase: true));

        // Assert
        result.Rejected.Should().BeTrue();
        result.Podcast.Should().BeNull();
        result.Episode.Should().BeNull();
        _mocker.GetMock<IPodcastAndEpisodeFactory>().Verify(
            x => x.CreatePodcastWithEpisode(It.IsAny<CategorisedItem>(), It.IsAny<string?>(), It.IsAny<string?>()), Times.Never);
        _mocker.GetMock<IPodcastRepository>().Verify(x => x.Save(It.IsAny<Podcast>()), Times.Never);
        _mocker.GetMock<IEpisodeRepository>().Verify(x => x.Save(It.IsAny<Episode>()), Times.Never);
    }

    [Fact(DisplayName =
        "A rejected create on an existing podcast saves neither the podcast nor an episode even when the rejected result still carries an episode and an enriched podcast, because the processor must not plan or commit a rejected result.")]
    public async Task rejected_result_is_never_planned_or_committed()
    {
        // Arrange
        var podcast = _fixture.CreateYouTubeReleaseAuthorityPodcastWithNegativeDelay();
        var item = YouTubeItem($"Episode {Phone}", podcast);
        _mocker.GetMock<IServiceLinkConflictGate>()
            .Setup(x => x.Evaluate(It.IsAny<CategorisedItem>(), It.IsAny<SubmitOptions>()))
            .Returns(ServiceLinkConflictOutcome.Proceed);
        _mocker.GetMock<IPodcastProcessor>()
            .Setup(x => x.AddEpisodeToExistingPodcast(It.IsAny<CategorisedItem>()))
            .ReturnsAsync(MobileVersionSubmitRefusal.Refuse(item) with
            {
                Episode = _fixture.CreateYouTubeCatalogueEpisode(),
                Podcast = podcast,
                PodcastResult = SubmitResultState.Enriched,
                EpisodeResult = SubmitResultState.Created
            });
        var sut = _mocker.CreateInstance<CategorisedItemProcessor>();

        // Act
        var result = await sut.ProcessCategorisedItem(item, new SubmitOptions(null, MatchOtherServices: true, PersistToDatabase: true));

        // Assert
        result.Rejected.Should().BeTrue();
        _mocker.GetMock<IPodcastRepository>().Verify(x => x.Save(It.IsAny<Podcast>()), Times.Never);
        _mocker.GetMock<IEpisodeRepository>().Verify(x => x.Save(It.IsAny<Episode>()), Times.Never);
    }

    [Fact(DisplayName =
        "A 📱 title to an existing podcast is refused before the language gate and the service-link-conflict gate run, so the curator is asked nothing about an item that is refused.")]
    public async Task refusal_comes_before_the_language_and_conflict_gates()
    {
        // Arrange
        var podcast = _fixture.CreateYouTubeReleaseAuthorityPodcastWithNegativeDelay();
        _mocker.Use<IPodcastProcessor>(_mocker.CreateInstance<PodcastProcessor>());
        var sut = _mocker.CreateInstance<CategorisedItemProcessor>();

        // Act
        var result = await sut.ProcessCategorisedItem(
            YouTubeItem($"Episode {Phone}", podcast),
            new SubmitOptions(null, MatchOtherServices: true, EnforceLanguageGate: true, PersistToDatabase: true));

        // Assert
        result.Rejected.Should().BeTrue();
        _mocker.GetMock<ICatalogueLanguageGate>().Verify(
            x => x.Evaluate(It.IsAny<CatalogueLanguageTexts>(), It.IsAny<bool>(), It.IsAny<SubmitOptions>(), It.IsAny<CancellationToken>()),
            Times.Never);
        _mocker.GetMock<IServiceLinkConflictGate>().Verify(
            x => x.Evaluate(It.IsAny<CategorisedItem>(), It.IsAny<SubmitOptions>()), Times.Never);
        _mocker.GetMock<IPodcastRepository>().Verify(x => x.Save(It.IsAny<Podcast>()), Times.Never);
        _mocker.GetMock<IEpisodeRepository>().Verify(x => x.Save(It.IsAny<Episode>()), Times.Never);
    }

    [Fact(DisplayName =
        "A language probe of a 📱 title to an existing podcast reports the refusal instead of a probe result.")]
    public async Task language_probe_reports_the_refusal()
    {
        // Arrange
        var podcast = _fixture.CreateYouTubeReleaseAuthorityPodcastWithNegativeDelay();
        _mocker.Use<IPodcastProcessor>(_mocker.CreateInstance<PodcastProcessor>());
        var sut = _mocker.CreateInstance<CategorisedItemProcessor>();

        // Act
        var result = await sut.ProcessCategorisedItem(
            YouTubeItem($"Episode {Phone}", podcast),
            new SubmitOptions(null, MatchOtherServices: true, LanguageProbe: true, PersistToDatabase: true));

        // Assert
        result.Rejected.Should().BeTrue();
        result.RejectionMessage.Should().Contain(Phone);
    }

    [Fact(DisplayName =
        "A staged commit whose plan-only submit is refused for a 📱 title is Rejected with the refusal message and writes nothing (no podcast and no episode saved).")]
    public async Task staged_commit_of_a_mobile_title_is_rejected_and_writes_nothing()
    {
        // Arrange
        var podcast = _fixture.CreateYouTubeReleaseAuthorityPodcastWithNegativeDelay();
        var refusal = MobileVersionSubmitRefusal.Refuse(YouTubeItem($"Episode {Phone}", podcast));
        _mocker.GetMock<IUrlSubmitter>()
            .Setup(x => x.Submit(It.IsAny<Uri>(), It.IsAny<IndexingContext>(), It.IsAny<SubmitOptions>()))
            .ReturnsAsync(refusal);
        var sut = _mocker.CreateInstance<StagedSubmissionCommitWriter>();

        // Act
        var result = await sut.Write(new StagedCommitWriteRequest(
            new Uri("https://www.youtube.com/watch?v=F9BDbjGjY9o"),
            new IndexingContext(),
            new StagedSubmissionDecision { Kind = ContentKind.Episode, ParentKind = StagedSubmissionParentKind.Podcast, ParentId = podcast.Id },
            podcast.Id,
            NewParent: false,
            ChildId: Guid.NewGuid(),
            ChildTitle: null,
            ChildDescription: null,
            NewParentName: null));

        // Assert
        result.Outcome.Should().Be(StagedCommitWriteOutcome.Rejected);
        result.Message.Should().Be(refusal.RejectionMessage);
        _mocker.GetMock<IPodcastRepository>().Verify(x => x.Save(It.IsAny<Podcast>()), Times.Never);
        _mocker.GetMock<IEpisodeRepository>().Verify(x => x.Save(It.IsAny<Episode>()), Times.Never);
    }
}
