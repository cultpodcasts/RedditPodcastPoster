using CultPodcasts.DatabasePublisher.Consistency;
using FluentAssertions;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;

namespace CultPodcasts.DatabasePublisher.Tests.BusinessRules;

[Collection(PublisherCollection.Name)]
public sealed class VanishedChildRules : IDisposable
{
    private readonly DomainTestFixture _fixture = new();
    private readonly PublisherScenario _scenario = new();

    public void Dispose() => _scenario.Dispose();

    [Fact(DisplayName =
        "Vanished children: when a podcast episode is in the previous file but no longer in Cosmos, then the run is " +
        "not blocked, the file is published without it and its id is listed with the before and after counts, " +
        "because Cosmos is the source of truth and a hard delete is deliberate but a bulk loss must be visible.")]
    public async Task a_podcast_episode_gone_from_cosmos_is_reported_and_never_blocks()
    {
        // Arrange
        var podcast = _scenario.GivenPodcast();
        var kept = _scenario.GivenEpisode(podcast, releasedDaysAgo: 1);
        var deletedId = _fixture.CreateGuid();
        _scenario.GivenExistingFileWithChildren(
            podcast.FileKey, podcast.Id, "episodes", (kept.Id, null), (deletedId, null));

        // Act
        var report = await _scenario.Publish();

        // Assert
        report.Applied.Should().BeTrue();
        report.Plan.IsBlocked.Should().BeFalse();
        report.VanishedChildren.Should().Equal(new VanishedChild(podcast.FileKey, deletedId));
        report.ChildCounts.Should().Equal(new ChildCountChange(podcast.FileKey, Before: 2, After: 1));
        _scenario.Files[podcast.FileKey].Should().NotContain(deletedId.ToString());
    }

    [Fact(DisplayName =
        "Vanished children: when a TV show episode is in the previous file but no longer in Cosmos, then the run is " +
        "not blocked and the episode id is listed, because the baseline reads TV show episodes as well as podcast " +
        "episodes.")]
    public async Task a_tv_show_episode_gone_from_cosmos_is_reported_and_never_blocks()
    {
        // Arrange
        var show = _scenario.GivenTvShow();
        var kept = _scenario.GivenTvShowEpisode(show, releasedDaysAgo: 1);
        var deletedId = _fixture.CreateGuid();
        _scenario.GivenExistingFileWithChildren(
            show.FileKey, show.Id, "episodes", (kept.Id, null), (deletedId, null));

        // Act
        var report = await _scenario.Publish();

        // Assert
        report.Applied.Should().BeTrue();
        report.VanishedChildren.Should().Equal(new VanishedChild(show.FileKey, deletedId));
        report.ChildCounts.Should().Equal(new ChildCountChange(show.FileKey, Before: 2, After: 1));
    }

    [Fact(DisplayName =
        "Vanished children: when a news report is in the previous file but no longer in Cosmos, then the run is not " +
        "blocked and the report id is listed, because the baseline reads news reports as well as episodes.")]
    public async Task a_news_report_gone_from_cosmos_is_reported_and_never_blocks()
    {
        // Arrange
        var organisation = _scenario.GivenNewsOrganisation();
        var kept = _scenario.GivenNewsReport(organisation, releasedDaysAgo: 1);
        var deletedId = _fixture.CreateGuid();
        _scenario.GivenExistingFileWithChildren(
            organisation.FileKey, organisation.Id, "reports", (kept.Id, null), (deletedId, null));

        // Act
        var report = await _scenario.Publish();

        // Assert
        report.Applied.Should().BeTrue();
        report.VanishedChildren.Should().Equal(new VanishedChild(organisation.FileKey, deletedId));
        report.ChildCounts.Should().Equal(new ChildCountChange(organisation.FileKey, Before: 2, After: 1));
    }

    [Fact(DisplayName =
        "Vanished children: when a child left its file but is published in another file (an episode that became a " +
        "film with its id), then it is not vanished, because it was moved and not lost.")]
    public async Task a_child_published_elsewhere_is_not_vanished()
    {
        // Arrange
        var podcast = _scenario.GivenPodcast();
        var kept = _scenario.GivenEpisode(podcast, releasedDaysAgo: 1);
        var made = _scenario.GivenEpisode(podcast, releasedDaysAgo: 2);
        var film = _scenario.GivenFilmFrom(podcast, made);
        _scenario.Episodes.Remove(made);
        _scenario.GivenExistingFileWithChildren(
            podcast.FileKey, podcast.Id, "episodes", (kept.Id, null), (film.Id, null));

        // Act
        var report = await _scenario.Publish();

        // Assert
        report.Applied.Should().BeTrue();
        report.VanishedChildren.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "Vanished children: when every child of the previous file is still published, then nothing is listed, " +
        "because the summary must only show a loss when there is one.")]
    public async Task nothing_is_listed_when_no_child_vanished()
    {
        // Arrange
        var podcast = _scenario.GivenPodcast();
        var episode = _scenario.GivenEpisode(podcast, releasedDaysAgo: 1);
        _scenario.GivenExistingFileWithChildren(podcast.FileKey, podcast.Id, "episodes", (episode.Id, null));

        // Act
        var report = await _scenario.Publish();

        // Assert
        report.Applied.Should().BeTrue();
        report.VanishedChildren.Should().BeEmpty();
        report.ChildCounts.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "Vanished children: when an item is renamed onto a key another file held, then the children it lost are " +
        "still listed, because the previous file is found by the item's id (#1953).")]
    public async Task a_rename_onto_an_occupied_key_still_reports_lost_children()
    {
        // Arrange
        var renamed = _scenario.GivenPodcast();
        var other = _scenario.GivenPodcast();
        var kept = _scenario.GivenEpisode(renamed, releasedDaysAgo: 1);
        var deletedId = _fixture.CreateGuid();
        var oldKey = renamed.FileKey;
        _scenario.GivenExistingFileWithChildren(oldKey, renamed.Id, "episodes", (kept.Id, null), (deletedId, null));
        var others = _scenario.GivenEpisode(other, releasedDaysAgo: 2);
        _scenario.GivenExistingFileWithChildren(other.FileKey, other.Id, "episodes", (others.Id, null));
        renamed.FileKey = other.FileKey;
        other.FileKey = oldKey;

        var blocked = await _scenario.Publish();

        // Act: the curator accepts the two keys changing hands.
        var report = await _scenario.Publish(new PublishOptions(
            AcceptedRemovals: blocked.Plan.Unexplained.Select(x => x.FileKey).ToList()));

        // Assert
        report.Applied.Should().BeTrue();
        report.VanishedChildren.Should().ContainSingle().Which.ChildId.Should().Be(deletedId);
    }
}
