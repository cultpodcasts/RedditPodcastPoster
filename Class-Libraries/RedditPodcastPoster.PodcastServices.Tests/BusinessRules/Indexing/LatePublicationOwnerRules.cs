using FluentAssertions;
using Moq;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.Models.Services;
using RedditPodcastPoster.PodcastServices.Abstractions;
using RedditPodcastPoster.PodcastServices.Abstractions.Models;
using RedditPodcastPoster.PodcastServices.Tests.Support;
using RedditPodcastPoster.UrlSubmission.Categorisation;
using RedditPodcastPoster.UrlSubmission.Models;
using RedditPodcastPoster.UrlSubmission.Services;

namespace RedditPodcastPoster.PodcastServices.Tests.BusinessRules.Indexing;

/// <summary>
/// #2298: an upload that two late-publication clues would join to a podcast episode is not joined when another owner
/// holds it, as it would not have been added either.
/// </summary>
public class LatePublicationOwnerRules
{
    private static readonly DateTime ReleasedSince = DomainTestFixture.UtcDateDaysAgo(400);

    private readonly DomainTestFixture _fixture = new();
    private readonly PodcastUpdaterTestHarness _harness = new();
    private readonly Podcast _podcast;
    private readonly Episode _stored;
    private readonly Episode _upload;

    public LatePublicationOwnerRules()
    {
        _podcast = _fixture.CreateSpotifyPrimaryPodcast(_fixture.CreateSpotifyId());
        _podcast.YouTubeChannelId = _fixture.CreateYouTubeChannelId();
        _podcast.YouTubePlaylistId = string.Empty;
        _harness.PodcastRepository.Seed(_podcast);
        var title = _fixture.CreateTitle(8);
        var length = TimeSpan.FromMinutes(30);
        _stored = _fixture.CreateStoredEpisodeWithSpotifyOnly(_podcast, release: DomainTestFixture.UtcDateDaysAgo(200));
        _stored.Title = title;
        _stored.Length = length;
        _harness.EpisodeRepository.Seed(_stored);
        _upload = _fixture.CreateYouTubeCatalogueEpisode(b => b
            .WithTitle(title)
            .WithDuration(length)
            .WithRelease(DomainTestFixture.UtcDateDaysAgo(2)));
        _harness.EpisodeProvider
            .Setup(x => x.GetEpisodes(_podcast, It.IsAny<IEnumerable<Episode>>(), It.IsAny<IndexingContext>()))
            .ReturnsAsync([_upload]);
    }

    [Fact(DisplayName = "A late upload that nobody else holds enriches the stored episode.")]
    public async Task unheld_upload_is_joined()
    {
        // Arrange
        var youTubeId = EpisodeServicePresence.YouTubeEpisodeId(_upload);

        // Act
        await Index();

        // Assert
        _harness.EpisodeRepository.SavedEpisodes.Should().Contain(x =>
            x.Id == _stored.Id && EpisodeServicePresence.YouTubeEpisodeId(x) == youTubeId);
    }

    [Theory(DisplayName =
        "A late upload whose URL a film, TV episode or news report owns is neither joined to a podcast episode nor " +
        "added.")]
    [InlineData(SubmitClassification.Film)]
    [InlineData(SubmitClassification.TvShowEpisode)]
    [InlineData(SubmitClassification.NewsReport)]
    public async Task catalogue_owned_upload_is_not_joined(string contentKind)
    {
        // Arrange
        var url = EpisodeServicePresence.TryGetUrl(_upload, ServiceKeys.YouTube)!;
        _harness.UrlMembershipLookup
            .Setup(x => x.FindCatalogueServiceUrlOwner(url, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new CatalogueServiceUrlOwner(contentKind, ParentName: null));

        // Act
        await Index();

        // Assert
        EpisodeServicePresence.YouTubeEpisodeId(_stored).Should().BeNullOrEmpty();
        _harness.EpisodeRepository.SavedEpisodes.Should().NotContain(x => x.Id == _upload.Id);
    }

    [Fact(DisplayName =
        "A late upload that a playlist-scoped sibling podcast on the channel already holds is neither joined to this " +
        "podcast's episode nor added.")]
    public async Task sibling_held_upload_is_not_joined()
    {
        // Arrange
        var sibling = _fixture.CreatePodcast(p =>
        {
            p.YouTubeChannelId = _podcast.YouTubeChannelId;
            p.YouTubePlaylistId = _fixture.CreateYouTubePlaylistId();
        });
        _harness.PodcastRepository.Seed(sibling);
        _harness.EpisodeRepository.Seed(_fixture.CreateStoredEpisode(sibling, e =>
        {
            e.ReleaseUtc = _upload.ReleaseUtc;
            EpisodeServicePresence.SetYouTubeIdentity(e, EpisodeServicePresence.YouTubeEpisodeId(_upload)!);
        }));

        // Act
        await Index();

        // Assert
        EpisodeServicePresence.YouTubeEpisodeId(_stored).Should().BeNullOrEmpty();
        _harness.EpisodeRepository.SavedEpisodes.Should().NotContain(x => x.Id == _upload.Id);
    }

    private Task Index() =>
        _harness.Updater.Update(
            _podcast,
            enrichOnly: false,
            PodcastUpdaterTestHarness.DefaultIndexingContext(ReleasedSince));
}
