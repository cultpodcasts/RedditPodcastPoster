using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using RedditPodcastPoster.EpisodeLookup.Extensions;
using RedditPodcastPoster.Episodes.Curation;
using RedditPodcastPoster.Episodes.Extensions;
using RedditPodcastPoster.Episodes.Matching;
using RedditPodcastPoster.Episodes.Merging;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.PodcastServices.Merging;

namespace RedditPodcastPoster.Episodes.Tests.BusinessRules.Merging;

/// <summary>
/// #1929: Created is a create-time UTC stamp on a podcast episode. The merger (indexer, provider-created episodes)
/// stamps an episode only when it becomes a new row, and a merge into an existing episode never rewrites it.
/// </summary>
public class EpisodeCreatedStampRules
{
    private readonly DomainTestFixture _fixture = new();

    private static EpisodeMerger Merger()
    {
        var services = new ServiceCollection();
        services.AddEpisodesDomain().AddEpisodeLookup();
        var provider = services.BuildServiceProvider();
        return new EpisodeMerger(
            provider.GetRequiredService<IEpisodePlatformMatcher>(),
            provider.GetRequiredService<IEpisodePlatformMerger>(),
            provider.GetRequiredService<IEpisodeMergeCandidateScorer>(),
            NullLogger<EpisodeMerger>.Instance);
    }

    private Episode IncomingSpotify(DateTime release, TimeSpan length, string title)
    {
        var spotifyId = _fixture.CreateSpotifyId();
        var episode = _fixture.CreateSpotifyCatalogueEpisode(spotifyId, title, _fixture.DefaultSpotifyUrl(spotifyId),
            release, length, "A description");
        episode.Subjects = [];
        return episode;
    }

    [Fact(DisplayName =
        "An incoming episode that matches no stored episode becomes a new row and is stamped with a UTC Created at that moment (#1929).")]
    public void a_new_row_is_stamped_created()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast();
        var incoming = IncomingSpotify(DomainTestFixture.UtcAtTime(-2, TimeSpan.FromHours(10)),
            TimeSpan.FromMinutes(40), _fixture.CreateTitle());
        var before = DateTime.UtcNow;

        // Act
        var result = Merger().MergeEpisodes(podcast, [], [incoming]);

        // Assert
        var added = result.AddedEpisodes.Should().ContainSingle().Subject;
        added.Created.Should().NotBeNull();
        added.Created!.Value.Kind.Should().Be(DateTimeKind.Utc);
        added.Created.Value.Should().BeOnOrAfter(before).And.BeOnOrBefore(DateTime.UtcNow);
    }

    [Fact(DisplayName =
        "A merge of an incoming episode into a stored episode never rewrites the stored episode's Created, and a stored episode with no Created stays without one (#1929).")]
    public void a_merge_never_rewrites_created()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast();
        var title = _fixture.CreateTitle();
        var release = DomainTestFixture.UtcAtTime(-2, TimeSpan.FromHours(10));
        var length = TimeSpan.FromMinutes(40);
        var stamped = _fixture.CreateStoredEpisode(podcast, e =>
        {
            e.Title = title;
            e.ReleaseUtc = release;
            e.Length = length;
            e.Subjects = [];
            e.Services = null;
            e.Ids = null;
            EpisodeServicePresence.SetYouTubeIdentity(e, "abcdefghijk");
            EpisodeServicePresence.Upsert(e, ServiceKeys.YouTube, _fixture.DefaultYouTubeUrl("abcdefghijk"), null);
        });
        var stamp = DateTime.SpecifyKind(DateTime.UtcNow.AddDays(-30), DateTimeKind.Utc);
        stamped.Created = stamp;
        var legacy = _fixture.CreateStoredEpisode(podcast, e =>
        {
            e.Title = _fixture.CreateTitle();
            e.ReleaseUtc = release.AddDays(-10);
            e.Length = length;
            e.Subjects = [];
            e.Created = null;
        });
        var incoming = IncomingSpotify(release, length, title);

        // Act
        var result = Merger().MergeEpisodes(podcast, [stamped, legacy], [incoming]);

        // Assert
        result.AddedEpisodes.Should().BeEmpty();
        stamped.Created.Should().Be(stamp);
        legacy.Created.Should().BeNull();
    }

    [Fact(DisplayName =
        "A split-off episode (a new row made by a submit overwrite) is stamped with a UTC Created at creation, because it is a new catalogue row (#1929).")]
    public void a_split_off_row_is_stamped_created()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast();
        var source = _fixture.CreateStoredEpisodeWithSpotifyOnly(podcast, release: DomainTestFixture.UtcAtTime(-2, TimeSpan.FromHours(9)));
        var before = DateTime.UtcNow;

        // Act
        var split = EpisodeServiceLinks.SplitOff(source, [ServiceKeys.Spotify]).Episode;

        // Assert
        split.Created.Should().NotBeNull();
        split.Created!.Value.Kind.Should().Be(DateTimeKind.Utc);
        split.Created.Value.Should().BeOnOrAfter(before).And.BeOnOrBefore(DateTime.UtcNow);
        source.Created.Should().BeNull();
    }
}
