using RedditPodcastPoster.Models.Podcasts;
using System.Linq.Expressions;
using FluentAssertions;
using Microsoft.Extensions.Options;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Catalogue.Episodes;
using RedditPodcastPoster.Catalogue.Podcasts;
using RedditPodcastPoster.Configuration.Options;
using RedditPodcastPoster.DependencyInjection;
using RedditPodcastPoster.Episodes.TestSupport.Fakes;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Models.News;
using RedditPodcastPoster.Models.Subjects;
using RedditPodcastPoster.Models.TvShows;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.PodcastServices.Abstractions.Heroes;
using RedditPodcastPoster.PodcastServices.Abstractions.Matching;
using RedditPodcastPoster.PodcastServices.Abstractions.Models;
using RedditPodcastPoster.PodcastServices.Tests.Support;
using RedditPodcastPoster.PodcastServices.Updaters;
using RedditPodcastPoster.Text.EliminationTerms;

namespace RedditPodcastPoster.PodcastServices.Tests.BusinessRules.Indexing;

public class CatalogueParentIndexingRules
{
    private static readonly DateTime ReleasedSince = DomainTestFixture.UtcDateDaysAgo(60);
    private static readonly TimeSpan PostableDuration =
        PodcastUpdaterTestHarness.DefaultPostingCriteria.MinimumDuration + TimeSpan.FromMinutes(5);

    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private readonly InterceptingLockStore _lockStore = new(new InMemoryParentIndexingLockStore());
    private readonly List<TvShowEpisode> _savedTvEpisodes = [];
    private readonly List<NewsReport> _savedReports = [];
    private readonly List<(Guid Id, CatalogueParentIndexerPatch Patch)> _showPatches = [];
    private readonly List<(Guid Id, CatalogueParentIndexerPatch Patch)> _organisationPatches = [];
    private readonly List<(Guid Id, CatalogueParentIndexerPatch Patch)> _newsShowPatches = [];
    private readonly Dictionary<Guid, TvShow> _shows = [];
    private readonly Dictionary<Guid, NewsOrganisation> _organisations = [];
    private readonly Dictionary<Guid, NewsShow> _newsShows = [];
    private List<TvShowEpisode> _storedTvEpisodes = [];
    private List<NewsReport> _storedReports = [];
    private IList<Episode> _discovered = [];
    private IList<Episode>? _existingPassedToProvider;
    private Func<IList<Episode>, IList<Episode>, EpisodeMergeResult> _merge =
        (_, added) => new EpisodeMergeResult(added, added, [], []);
    private Func<IEnumerable<Episode>, FilterResult> _filter = _ => new FilterResult([]);
    private readonly List<Podcast> _podcasts = [];
    private readonly List<Episode> _podcastEpisodes = [];

    public CatalogueParentIndexingRules()
    {
        _mocker.Use(Options.Create(PodcastUpdaterTestHarness.DefaultPostingCriteria));
        _mocker.Use<TimeProvider>(TimeProvider.System);
        _mocker.Use<IParentIndexingLockStore>(_lockStore);

        var tvShows = _mocker.GetMock<ITvShowRepository>();
        tvShows.Setup(x => x.GetTvShow(It.IsAny<Guid>()))
            .ReturnsAsync((Guid id) => _shows.GetValueOrDefault(id));
        tvShows.Setup(x => x.GetAllBy(It.IsAny<Expression<Func<TvShow, bool>>>()))
            .Returns(() => _shows.Values.ToAsyncEnumerable());
        tvShows.Setup(x => x.PatchIndexerState(It.IsAny<Guid>(), It.IsAny<CatalogueParentIndexerPatch>()))
            .Callback((Guid id, CatalogueParentIndexerPatch patch) => _showPatches.Add((id, patch)))
            .ReturnsAsync(true);

        var organisations = _mocker.GetMock<INewsOrganisationRepository>();
        organisations.Setup(x => x.GetNewsOrganisation(It.IsAny<Guid>()))
            .ReturnsAsync((Guid id) => _organisations.GetValueOrDefault(id));
        organisations.Setup(x => x.GetAllBy(It.IsAny<Expression<Func<NewsOrganisation, bool>>>()))
            .Returns(() => _organisations.Values.ToAsyncEnumerable());
        organisations.Setup(x => x.PatchIndexerState(It.IsAny<Guid>(), It.IsAny<CatalogueParentIndexerPatch>()))
            .Callback((Guid id, CatalogueParentIndexerPatch patch) => _organisationPatches.Add((id, patch)))
            .ReturnsAsync(true);

        var newsShows = _mocker.GetMock<INewsShowRepository>();
        newsShows.Setup(x => x.GetNewsShow(It.IsAny<Guid>()))
            .ReturnsAsync((Guid id) => _newsShows.GetValueOrDefault(id));
        newsShows.Setup(x => x.GetAllBy(It.IsAny<Expression<Func<NewsShow, bool>>>()))
            .Returns(() => _newsShows.Values.ToAsyncEnumerable());
        newsShows.Setup(x => x.PatchIndexerState(It.IsAny<Guid>(), It.IsAny<CatalogueParentIndexerPatch>()))
            .Callback((Guid id, CatalogueParentIndexerPatch patch) => _newsShowPatches.Add((id, patch)))
            .ReturnsAsync(true);

        var tvEpisodes = _mocker.GetMock<ITvShowEpisodeRepository>();
        tvEpisodes.Setup(x => x.GetByTvShowId(It.IsAny<Guid>(), It.IsAny<Expression<Func<TvShowEpisode, bool>>>()))
            .Returns((Guid id, Expression<Func<TvShowEpisode, bool>> _) =>
                _storedTvEpisodes.Where(x => x.TvShowId == id).ToAsyncEnumerable());
        tvEpisodes.Setup(x => x.Save(It.IsAny<IEnumerable<TvShowEpisode>>()))
            .Callback((IEnumerable<TvShowEpisode> episodes) => _savedTvEpisodes.AddRange(episodes))
            .Returns(Task.CompletedTask);

        var reports = _mocker.GetMock<INewsReportRepository>();
        reports.Setup(x => x.GetByNewsOrganisationId(It.IsAny<Guid>(), It.IsAny<Expression<Func<NewsReport, bool>>>()))
            .Returns((Guid id, Expression<Func<NewsReport, bool>> _) =>
                _storedReports.Where(x => x.NewsOrganisationId == id).ToAsyncEnumerable());
        reports.Setup(x => x.Save(It.IsAny<IEnumerable<NewsReport>>()))
            .Callback((IEnumerable<NewsReport> items) => _savedReports.AddRange(items))
            .Returns(Task.CompletedTask);

        _mocker.GetMock<IEpisodeProvider>()
            .Setup(x => x.GetEpisodes(It.IsAny<PodcastBase>(), It.IsAny<IEnumerable<Episode>>(), It.IsAny<IndexingContext>()))
            .ReturnsAsync((PodcastBase _, IEnumerable<Episode> existing, IndexingContext _) =>
            {
                _existingPassedToProvider = existing.ToList();
                return _discovered.ToList();
            });
        _mocker.GetMock<IEpisodeMerger>()
            .Setup(x => x.MergeEpisodes(It.IsAny<PodcastBase>(), It.IsAny<IEnumerable<Episode>>(), It.IsAny<IEnumerable<Episode>>()))
            .Returns((PodcastBase _, IEnumerable<Episode> existing, IEnumerable<Episode> incoming) =>
                _merge(existing.ToList(), incoming.ToList()));
        _mocker.GetMock<IPodcastFilter>()
            .Setup(x => x.Filter(It.IsAny<PodcastBase>(), It.IsAny<IEnumerable<Episode>>(), It.IsAny<List<string>>()))
            .Returns((PodcastBase _, IEnumerable<Episode> episodes, List<string> _) => _filter(episodes));

        _mocker.GetMock<IPodcastRepository>()
            .Setup(x => x.GetAllBy(It.IsAny<Expression<Func<Podcast, bool>>>()))
            .Returns((Expression<Func<Podcast, bool>> predicate) =>
                _podcasts.Where(predicate.Compile()).ToAsyncEnumerable());
        _mocker.GetMock<IPodcastRepository>()
            .Setup(x => x.GetPodcast(It.IsAny<Guid>()))
            .ReturnsAsync((Guid id) => _podcasts.SingleOrDefault(x => x.Id == id));
        _mocker.GetMock<IEpisodeRepository>()
            .Setup(x => x.GetByPodcastId(It.IsAny<Guid>(), It.IsAny<Expression<Func<Episode, bool>>>()))
            .Returns((Guid id, Expression<Func<Episode, bool>> _) =>
                _podcastEpisodes.Where(x => x.PodcastId == id).ToAsyncEnumerable());

        _mocker.GetMock<IEliminationTermsProvider>()
            .Setup(x => x.GetEliminationTerms())
            .Returns(new EliminationTerms());
        _mocker.GetMock<IAsyncInstance<IEliminationTermsProvider>>()
            .Setup(x => x.GetAsync())
            .ReturnsAsync(() => _mocker.GetMock<IEliminationTermsProvider>().Object);
    }

    private CatalogueParentsUpdater Sut => _mocker.CreateInstance<CatalogueParentsUpdater>();

    private static IndexingContext Context() => new(ReleasedSince);

    private Podcast AutoIndexedYouTubePodcast() =>
        _fixture.CreateYouTubeReleaseAuthorityPodcast(_fixture.CreateYouTubeChannelId(), 0) is var podcast
            ? WithIndexAll(podcast)
            : throw new InvalidOperationException();

    private static Podcast WithIndexAll(Podcast podcast)
    {
        podcast.IndexAllEpisodes = true;
        return podcast;
    }

    private TvShow SeedTvShow(Podcast podcast)
    {
        var show = CatalogueParentKindMapper.ToTvShow(podcast);
        _shows[show.Id] = show;
        return show;
    }

    private NewsOrganisation SeedOrganisation(Podcast podcast)
    {
        var organisation = CatalogueParentKindMapper.ToNewsOrganisation(podcast);
        _organisations[organisation.Id] = organisation;
        return organisation;
    }

    private NewsShow SeedNewsShow(NewsOrganisation organisation, Podcast? podcast = null)
    {
        var show = new NewsShow(_fixture.CreateTitle())
        {
            Id = _fixture.CreateGuid(),
            NewsOrganisationId = organisation.Id,
            NewsOrganisationName = organisation.Name,
            Indexing = new CatalogueIndexingSource { IndexAllEpisodes = true }
        };
        if (podcast is not null)
        {
            show.Indexing.YouTubeChannelId = podcast.YouTubeChannelId;
        }

        _newsShows[show.Id] = show;
        return show;
    }

    [Fact(DisplayName =
        "Catalogue parent indexing: when an auto-indexed TV show has a new YouTube video, then it is saved as a " +
        "TvShowEpisode under that show with the show's name and LastIndexed is set, because migrated TV shows must " +
        "keep getting new episodes.")]
    public async Task new_video_on_tv_show_is_saved_as_tv_show_episode()
    {
        // Arrange
        var show = SeedTvShow(AutoIndexedYouTubePodcast());
        var discovered = _fixture.CreateYouTubeCatalogueEpisode(b => b.WithRelease(DomainTestFixture.UtcDateDaysAgo(1)).WithDuration(PostableDuration));
        _discovered = [discovered];

        // Act
        var success = await Sut.UpdateParents([show.Id], Context());

        // Assert
        success.Should().BeTrue();
        _savedTvEpisodes.Should().ContainSingle();
        var saved = _savedTvEpisodes.Single();
        saved.Id.Should().Be(discovered.Id);
        saved.TvShowId.Should().Be(show.Id);
        saved.TvShowName.Should().Be(show.Name);
        saved.Title.Should().Be(discovered.Title);
        saved.Services.Should().ContainKey(ServiceKeys.YouTube);
        var patch = _showPatches.Should().ContainSingle().Subject;
        patch.Id.Should().Be(show.Id);
        patch.Patch.LastIndexed.Should().NotBeNull();
        patch.Patch.LatestReleased.Should().Be(discovered.ReleaseUtc);
    }

    [Fact(DisplayName =
        "Catalogue parent indexing: when an auto-indexed news organisation has a new video, then it is saved as a " +
        "NewsReport under that organisation, because migrated news channels must keep getting new reports.")]
    public async Task new_video_on_news_organisation_is_saved_as_news_report()
    {
        // Arrange
        var organisation = SeedOrganisation(AutoIndexedYouTubePodcast());
        var discovered = _fixture.CreateYouTubeCatalogueEpisode(b => b.WithRelease(DomainTestFixture.UtcDateDaysAgo(1)).WithDuration(PostableDuration));
        _discovered = [discovered];

        // Act
        var success = await Sut.UpdateParents([organisation.Id], Context());

        // Assert
        success.Should().BeTrue();
        var saved = _savedReports.Should().ContainSingle().Subject;
        saved.Id.Should().Be(discovered.Id);
        saved.NewsOrganisationId.Should().Be(organisation.Id);
        saved.NewsOrganisationName.Should().Be(organisation.Name);
        _organisationPatches.Should().ContainSingle().Which.Id.Should().Be(organisation.Id);
        _savedTvEpisodes.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "Catalogue parent indexing: when the podcast a news organisation was migrated from still exists under the same " +
        "id (a move that stopped before deleting the source), then the organisation is skipped with a warning and " +
        "nothing is saved for it, because the podcast is still indexed and indexing both would save each video twice.")]
    public async Task half_moved_news_organisation_is_not_indexed()
    {
        // Arrange
        var source = AutoIndexedYouTubePodcast();
        var organisation = SeedOrganisation(source);
        _podcasts.Add(source);
        _discovered = [_fixture.CreateYouTubeCatalogueEpisode(b => b.WithRelease(DomainTestFixture.UtcDateDaysAgo(1)).WithDuration(PostableDuration))];

        // Act
        var success = await Sut.UpdateParents([organisation.Id], Context());

        // Assert
        success.Should().BeTrue("a half-finished move is not an indexing failure");
        _savedReports.Should().BeEmpty();
        _organisationPatches.Should().BeEmpty();
        _mocker.GetMock<IEpisodeProvider>().Verify(
            x => x.GetEpisodes(It.IsAny<PodcastBase>(), It.IsAny<IEnumerable<Episode>>(), It.IsAny<IndexingContext>()),
            Times.Never);
    }

    [Theory(DisplayName =
        "Catalogue parent indexing: when a podcast with the news organisation's id still exists but the podcast pass " +
        "would not index it (removed, not auto-indexed, or only a whitespace title regex), then the organisation is " +
        "indexed, because skipping it would leave nothing indexing the outlet.")]
    [InlineData(true, true, "")]
    [InlineData(false, false, "")]
    [InlineData(false, false, " ")]
    [InlineData(null, false, " \t ")]
    public async Task same_id_podcast_not_indexed_by_podcast_pass_does_not_defer_the_parent(
        bool? removed, bool indexAll, string regex)
    {
        // Arrange
        var source = AutoIndexedYouTubePodcast();
        var organisation = SeedOrganisation(source);
        source.Removed = removed;
        source.IndexAllEpisodes = indexAll;
        source.EpisodeIncludeTitleRegex = regex;
        _podcasts.Add(source);
        _discovered = [_fixture.CreateYouTubeCatalogueEpisode(b => b.WithRelease(DomainTestFixture.UtcDateDaysAgo(1)).WithDuration(PostableDuration))];

        // Act
        var success = await Sut.UpdateParents([organisation.Id], Context());

        // Assert
        success.Should().BeTrue();
        _savedReports.Should().ContainSingle().Which.NewsOrganisationId.Should().Be(organisation.Id);
    }

    [Theory(DisplayName =
        "Catalogue parent indexing: when a podcast with the news organisation's id still exists and the podcast pass " +
        "would index it (index-all, or a title regex only, with removed absent or false), then the organisation is " +
        "skipped, because the podcast is still indexed and indexing both would save each video twice.")]
    [InlineData(null, true, "")]
    [InlineData(false, true, "")]
    [InlineData(null, false, "Episode \\d+")]
    [InlineData(false, false, "Episode \\d+")]
    public async Task same_id_podcast_indexed_by_podcast_pass_defers_the_parent(
        bool? removed, bool indexAll, string regex)
    {
        // Arrange
        var source = AutoIndexedYouTubePodcast();
        var organisation = SeedOrganisation(source);
        source.Removed = removed;
        source.IndexAllEpisodes = indexAll;
        source.EpisodeIncludeTitleRegex = regex;
        _podcasts.Add(source);
        _discovered = [_fixture.CreateYouTubeCatalogueEpisode(b => b.WithRelease(DomainTestFixture.UtcDateDaysAgo(1)).WithDuration(PostableDuration))];

        // Act
        var success = await Sut.UpdateParents([organisation.Id], Context());

        // Assert
        success.Should().BeTrue("a half-finished move is not an indexing failure");
        _savedReports.Should().BeEmpty();
        _organisationPatches.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "Catalogue parent indexing: when the podcast a TV show was migrated from still exists under the same id, then " +
        "the show is skipped and the next parent is still indexed, because only the half-moved parent defers to its podcast.")]
    public async Task half_moved_tv_show_is_skipped_and_next_parent_indexed()
    {
        // Arrange
        var halfMovedSource = AutoIndexedYouTubePodcast();
        var halfMoved = SeedTvShow(halfMovedSource);
        _podcasts.Add(halfMovedSource);
        var moved = SeedTvShow(AutoIndexedYouTubePodcast());
        _discovered = [_fixture.CreateYouTubeCatalogueEpisode(b => b.WithRelease(DomainTestFixture.UtcDateDaysAgo(1)).WithDuration(PostableDuration))];

        // Act
        var success = await Sut.UpdateParents([halfMoved.Id, moved.Id], Context());

        // Assert
        success.Should().BeTrue();
        _savedTvEpisodes.Should().ContainSingle().Which.TvShowId.Should().Be(moved.Id);
        _showPatches.Select(patch => patch.Id).Should().Equal(moved.Id);
    }

    [Fact(DisplayName =
        "Catalogue parent indexing: when a news organisation indexes a whole YouTube channel it shares with a " +
        "podcast scoped to one playlist of that channel, then a video the podcast already holds is not also saved " +
        "as a NewsReport, while other channel videos are, because the playlist's videos belong to the podcast.")]
    public async Task shared_channel_video_held_by_playlist_podcast_is_not_a_news_report()
    {
        // Arrange
        var source = AutoIndexedYouTubePodcast();
        source.YouTubePlaylistId = string.Empty;
        var organisation = SeedOrganisation(source);
        var playlistShow = _fixture.CreatePodcast(p =>
        {
            p.YouTubeChannelId = source.YouTubeChannelId;
            p.YouTubePlaylistId = _fixture.CreateYouTubePlaylistId();
        });
        _podcasts.Add(playlistShow);
        var inPlaylist = _fixture.CreateYouTubeCatalogueEpisode(b => b.WithRelease(DomainTestFixture.UtcDateDaysAgo(1)).WithDuration(PostableDuration));
        var channelOnly = _fixture.CreateYouTubeCatalogueEpisode(b => b.WithRelease(DomainTestFixture.UtcDateDaysAgo(1)).WithDuration(PostableDuration));
        _podcastEpisodes.Add(_fixture.CreateStoredEpisode(playlistShow, e => e.Ids = new EpisodeIds { YouTube = inPlaylist.Ids!.YouTube }));
        _discovered = [inPlaylist, channelOnly];

        // Act
        var success = await Sut.UpdateParents([organisation.Id], Context());

        // Assert
        success.Should().BeTrue();
        _savedReports.Should().ContainSingle().Which.Id.Should().Be(channelOnly.Id);
    }

    [Fact(DisplayName =
        "Catalogue parent indexing: a channel-wide podcast on the same channel does not exclude its videos from " +
        "the parent, because only playlist-scoped podcasts carve videos out of a channel.")]
    public async Task only_playlist_scoped_podcasts_exclude_videos()
    {
        // Arrange
        var source = AutoIndexedYouTubePodcast();
        source.YouTubePlaylistId = string.Empty;
        var organisation = SeedOrganisation(source);
        var channelWide = _fixture.CreatePodcast(p =>
        {
            p.YouTubeChannelId = source.YouTubeChannelId;
            p.YouTubePlaylistId = string.Empty;
        });
        _podcasts.Add(channelWide);
        var video = _fixture.CreateYouTubeCatalogueEpisode(b => b.WithRelease(DomainTestFixture.UtcDateDaysAgo(1)).WithDuration(PostableDuration));
        _podcastEpisodes.Add(_fixture.CreateStoredEpisode(channelWide, e => e.Ids = new EpisodeIds { YouTube = video.Ids!.YouTube }));
        _discovered = [video];

        // Act
        var success = await Sut.UpdateParents([organisation.Id], Context());

        // Assert
        success.Should().BeTrue();
        _savedReports.Should().ContainSingle().Which.Id.Should().Be(video.Id);
    }

    [Fact(DisplayName =
        "Catalogue parent indexing: when a parent is not auto-indexed (no indexing settings, or neither index-all " +
        "nor an include-title regex), then nothing is discovered or saved, because only auto-indexed podcasts were " +
        "indexed before migration.")]
    public async Task parent_without_auto_index_is_skipped()
    {
        // Arrange
        var notAutoIndexed = _fixture.CreateYouTubeReleaseAuthorityPodcast(_fixture.CreateYouTubeChannelId(), 0);
        notAutoIndexed.IndexAllEpisodes = false;
        notAutoIndexed.EpisodeIncludeTitleRegex = string.Empty;
        var show = SeedTvShow(notAutoIndexed);
        var bare = SeedOrganisation(AutoIndexedYouTubePodcast());
        bare.Indexing = null;
        _discovered = [_fixture.CreateYouTubeCatalogueEpisode()];

        // Act
        var success = await Sut.UpdateParents([show.Id, bare.Id], Context());

        // Assert
        success.Should().BeTrue();
        _existingPassedToProvider.Should().BeNull();
        _savedTvEpisodes.Should().BeEmpty();
        _savedReports.Should().BeEmpty();
        _showPatches.Should().BeEmpty();
        _organisationPatches.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "Catalogue parent indexing: when a parent is removed, then it is not indexed, because removed podcasts are " +
        "not indexed either.")]
    public async Task removed_parent_is_skipped()
    {
        // Arrange
        var show = SeedTvShow(AutoIndexedYouTubePodcast());
        show.Removed = true;
        _discovered = [_fixture.CreateYouTubeCatalogueEpisode()];

        // Act
        await Sut.UpdateParents([show.Id], Context());

        // Assert
        _existingPassedToProvider.Should().BeNull();
        _savedTvEpisodes.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "Catalogue parent indexing: when a removed parent has IndexRemoved, then GetIndexableParentIds still includes " +
        "it, because IndexRemoved opts removed parents back into hourly Index so Cosmos stays fresh (#1606).")]
    public async Task indexable_parent_ids_include_removed_with_index_removed()
    {
        // Arrange
        var listed = SeedTvShow(AutoIndexedYouTubePodcast());
        var removedWithIndex = SeedOrganisation(AutoIndexedYouTubePodcast());
        removedWithIndex.Removed = true;
        removedWithIndex.IndexRemoved = true;
        var removedOnly = SeedTvShow(AutoIndexedYouTubePodcast());
        removedOnly.Removed = true;

        // Act
        var ids = await Sut.GetIndexableParentIds();

        // Assert
        ids.Should().Equal(new[] { listed.Id, removedWithIndex.Id }.Order());
    }

    [Fact(DisplayName =
        "Catalogue parent indexing: when a removed TV show has IndexRemoved, then UpdateParents still discovers and " +
        "saves, because IndexRemoved keeps hourly Index running while public surfaces stay on Removed (#1606).")]
    public async Task removed_parent_with_index_removed_is_indexed_hourly()
    {
        // Arrange
        var show = SeedTvShow(AutoIndexedYouTubePodcast());
        show.Removed = true;
        show.IndexRemoved = true;
        var discovered = _fixture.CreateYouTubeCatalogueEpisode(b =>
            b.WithRelease(DomainTestFixture.UtcDateDaysAgo(1)).WithDuration(PostableDuration));
        _discovered = [discovered];

        // Act
        var success = await Sut.UpdateParents([show.Id], Context());

        // Assert
        success.Should().BeTrue();
        _savedTvEpisodes.Should().ContainSingle().Which.Id.Should().Be(discovered.Id);
        _showPatches.Should().ContainSingle().Which.Id.Should().Be(show.Id);
    }

    [Fact(DisplayName =
        "On-demand parent index: when a removed news organisation has IndexRemoved, then IndexParent indexes and " +
        "returns changed items, because IndexRemoved opts the parent back into on-demand Index (#1606).")]
    public async Task index_parent_removed_with_index_removed_indexes()
    {
        // Arrange
        var organisation = SeedOrganisation(AutoIndexedYouTubePodcast());
        organisation.Removed = true;
        organisation.IndexRemoved = true;
        var discovered = _fixture.CreateYouTubeCatalogueEpisode(b =>
            b.WithRelease(DomainTestFixture.UtcDateDaysAgo(1)).WithDuration(PostableDuration));
        _discovered = [discovered];

        // Act
        var result = await Sut.IndexParent(organisation, Context());

        // Assert
        result.Status.Should().Be(CatalogueParentIndexStatus.Indexed);
        result.Changed.Should().ContainSingle().Which.Id.Should().Be(discovered.Id);
        _savedReports.Should().ContainSingle().Which.NewsOrganisationId.Should().Be(organisation.Id);
    }

    [Fact(DisplayName =
        "Catalogue parent indexing: a news show with a new YouTube video is saved as a NewsReport carrying the " +
        "show and its organisation, with the show's LastIndexed patched, because the hourly pass must index shows " +
        "exactly like organisations (#1644).")]
    public async Task new_video_on_news_show_is_saved_as_news_report()
    {
        // Arrange
        var organisation = SeedOrganisation(AutoIndexedYouTubePodcast());
        var podcast = AutoIndexedYouTubePodcast();
        var show = SeedNewsShow(organisation, podcast);
        var discovered = _fixture.CreateYouTubeCatalogueEpisode(b =>
            b.WithRelease(DomainTestFixture.UtcDateDaysAgo(1)).WithDuration(PostableDuration));
        _discovered = [discovered];

        // Act
        var success = await Sut.UpdateParents([show.Id], Context());

        // Assert
        success.Should().BeTrue();
        var saved = _savedReports.Should().ContainSingle().Subject;
        saved.Id.Should().Be(discovered.Id);
        saved.NewsOrganisationId.Should().Be(organisation.Id);
        saved.NewsShowId.Should().Be(show.Id);
        saved.NewsShowName.Should().Be(show.Name);
        _newsShowPatches.Should().ContainSingle().Which.Id.Should().Be(show.Id);
    }

    [Fact(DisplayName =
        "Catalogue parent indexing: when a news show's denormalised organisation name is stale, then a new report " +
        "saved under the show carries the live organisation's name, because the indexer holds the organisation and " +
        "must not copy a name the organisation rename has not reached (#1650).")]
    public async Task new_report_under_news_show_carries_the_live_organisation_name()
    {
        // Arrange
        var organisation = SeedOrganisation(AutoIndexedYouTubePodcast());
        var show = SeedNewsShow(organisation, AutoIndexedYouTubePodcast());
        show.NewsOrganisationName = _fixture.CreateTitleNotContainedIn(organisation.Name);
        _discovered = [_fixture.CreateYouTubeCatalogueEpisode(b =>
            b.WithRelease(DomainTestFixture.UtcDateDaysAgo(1)).WithDuration(PostableDuration))];

        // Act
        var success = await Sut.UpdateParents([show.Id], Context());

        // Assert
        success.Should().BeTrue();
        var saved = _savedReports.Should().ContainSingle().Subject;
        saved.NewsShowId.Should().Be(show.Id);
        saved.NewsOrganisationName.Should().Be(organisation.Name);
    }

    [Fact(DisplayName =
        "Catalogue parent indexing: an on-demand index of a news show whose owning organisation is removed is refused " +
        "as NotIndexable (Removed) and saves nothing, because its reports stay suppressed until the organisation is " +
        "restored (#1644).")]
    public async Task news_show_under_removed_organisation_is_skipped()
    {
        // Arrange
        var organisation = SeedOrganisation(AutoIndexedYouTubePodcast());
        organisation.Removed = true;
        var show = SeedNewsShow(organisation, AutoIndexedYouTubePodcast());
        _discovered = [_fixture.CreateYouTubeCatalogueEpisode(b =>
            b.WithRelease(DomainTestFixture.UtcDateDaysAgo(1)).WithDuration(PostableDuration))];

        // Act
        var result = await Sut.IndexParent(show, Context());
        var hourlySuccess = await Sut.UpdateParents([show.Id], Context());

        // Assert
        result.Status.Should().Be(CatalogueParentIndexStatus.NotIndexable);
        result.NotIndexableReason.Should().Be(CatalogueParentNotIndexableReason.Removed);
        hourlySuccess.Should().BeTrue();
        _savedReports.Should().BeEmpty();
        _newsShowPatches.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "Catalogue parent indexing: when a same-id podcast is Removed with IndexRemoved and would be indexed by the " +
        "podcast pass, then the organisation is deferred, because IndexRemoved makes the podcast pass still index it " +
        "and indexing both would save each video twice (#1606).")]
    public async Task same_id_podcast_removed_with_index_removed_defers_the_parent()
    {
        // Arrange
        var source = AutoIndexedYouTubePodcast();
        source.Removed = true;
        source.IndexRemoved = true;
        var organisation = SeedOrganisation(source);
        _podcasts.Add(source);
        _discovered = [_fixture.CreateYouTubeCatalogueEpisode(b =>
            b.WithRelease(DomainTestFixture.UtcDateDaysAgo(1)).WithDuration(PostableDuration))];

        // Act
        var success = await Sut.UpdateParents([organisation.Id], Context());

        // Assert
        success.Should().BeTrue();
        _savedReports.Should().BeEmpty();
        _organisationPatches.Should().BeEmpty();
        _mocker.GetMock<IEpisodeProvider>().Verify(
            x => x.GetEpisodes(It.IsAny<PodcastBase>(), It.IsAny<IEnumerable<Episode>>(), It.IsAny<IndexingContext>()),
            Times.Never);
    }

    [Fact(DisplayName =
        "Catalogue parent indexing: when the merger enriches a stored news report that has a YouTube url but no " +
        "compact YouTubeId, then the saved report gets YouTubeId from that url, because search reads the compact id " +
        "and a url-only report shows no YouTube icon.")]
    public async Task merged_news_report_syncs_compact_youtube_id()
    {
        // Arrange
        var podcast = AutoIndexedYouTubePodcast();
        var organisation = SeedOrganisation(podcast);
        var storedEpisode = _fixture.CreateStoredEpisodeWithYouTubeOnly(podcast, release: DomainTestFixture.UtcDateDaysAgo(5));
        var stored = CatalogueParentKindMapper.ToNewsReport(storedEpisode, organisation);
        stored.YouTubeId = null;
        _storedReports = [stored];
        _merge = (existing, _) => new EpisodeMergeResult(existing, [], [(existing[0], existing[0])], []);

        // Act
        await Sut.UpdateParents([organisation.Id], Context());

        // Assert
        var saved = _savedReports.Should().ContainSingle().Subject;
        saved.Id.Should().Be(stored.Id);
        saved.YouTubeId.Should().Be(storedEpisode.Ids!.YouTube);
    }

    [Fact(DisplayName =
        "Catalogue parent indexing: stored playables are passed to discovery with their YouTube id read from the " +
        "services URL, because playables store no provider ids and the merger matches on them.")]
    public async Task stored_playables_carry_provider_ids_from_services()
    {
        // Arrange
        var podcast = AutoIndexedYouTubePodcast();
        var show = SeedTvShow(podcast);
        var storedEpisode = _fixture.CreateStoredEpisodeWithYouTubeOnly(podcast, release: DomainTestFixture.UtcDateDaysAgo(5));
        _storedTvEpisodes = [CatalogueParentKindMapper.ToTvShowEpisode(storedEpisode, show)];

        // Act
        await Sut.UpdateParents([show.Id], Context());

        // Assert
        var passed = _existingPassedToProvider.Should().ContainSingle().Subject;
        passed.Id.Should().Be(storedEpisode.Id);
        passed.PodcastId.Should().Be(show.Id);
        passed.Ids!.YouTube.Should().Be(storedEpisode.Ids!.YouTube);
        _savedTvEpisodes.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "Catalogue parent indexing: when elimination terms remove a stored playable, then that playable is saved " +
        "as removed, because term filtering applies to every kind the indexer reads.")]
    public async Task term_filtered_playable_is_saved_removed()
    {
        // Arrange
        var podcast = AutoIndexedYouTubePodcast();
        var organisation = SeedOrganisation(podcast);
        var storedEpisode = _fixture.CreateStoredEpisodeWithYouTubeOnly(podcast, release: DomainTestFixture.UtcDateDaysAgo(5));
        _storedReports = [CatalogueParentKindMapper.ToNewsReport(storedEpisode, organisation)];
        _filter = episodes => new FilterResult(
            episodes.Where(x => x.Id == storedEpisode.Id).Select(x => new FilteredEpisode(x, ["term"])).ToList());

        // Act
        await Sut.UpdateParents([organisation.Id], Context());

        // Assert
        var saved = _savedReports.Should().ContainSingle().Subject;
        saved.Id.Should().Be(storedEpisode.Id);
        saved.Removed.Should().BeTrue();
    }

    [Fact(DisplayName =
        "Catalogue parent indexing: when one parent fails, then the others are still indexed and the pass reports " +
        "failure, because one bad channel must not stop the hourly pass.")]
    public async Task one_failing_parent_does_not_stop_the_rest()
    {
        // Arrange
        var failing = SeedTvShow(AutoIndexedYouTubePodcast());
        var healthy = SeedOrganisation(AutoIndexedYouTubePodcast());
        _mocker.GetMock<ITvShowEpisodeRepository>()
            .Setup(x => x.GetByTvShowId(failing.Id, It.IsAny<Expression<Func<TvShowEpisode, bool>>>()))
            .Throws(new InvalidOperationException("synthetic failure"));
        _discovered = [_fixture.CreateYouTubeCatalogueEpisode(b => b.WithRelease(DomainTestFixture.UtcDateDaysAgo(1)).WithDuration(PostableDuration))];

        // Act
        var success = await Sut.UpdateParents([failing.Id, healthy.Id], Context());

        // Assert
        success.Should().BeFalse();
        _savedReports.Should().ContainSingle();
    }

    [Fact(DisplayName =
        "Catalogue parent indexing: indexable parent ids are the auto-indexed, non-removed TV shows, news " +
        "organisations and news shows in id order, because the hourly passes split them like podcast ids.")]
    public async Task indexable_parent_ids_are_auto_indexed_and_ordered()
    {
        // Arrange
        var show = SeedTvShow(AutoIndexedYouTubePodcast());
        var organisation = SeedOrganisation(AutoIndexedYouTubePodcast());
        var newsShow = SeedNewsShow(organisation);
        var removed = SeedTvShow(AutoIndexedYouTubePodcast());
        removed.Removed = true;
        var bare = SeedOrganisation(AutoIndexedYouTubePodcast());
        bare.Indexing = null;

        // Act
        var ids = await Sut.GetIndexableParentIds();

        // Assert
        ids.Should().Equal(new[] { show.Id, organisation.Id, newsShow.Id }.Order());
    }

    [Fact(DisplayName =
        "Catalogue parent indexing: discovery runs with the podcast settings the parent kept (channel, release " +
        "authority, include-title regex), because the parent must be discovered exactly as its podcast was.")]
    public async Task discovery_uses_the_kept_podcast_settings()
    {
        // Arrange
        var podcast = AutoIndexedYouTubePodcast();
        podcast.IndexAllEpisodes = false;
        podcast.EpisodeIncludeTitleRegex = "Episode \\d+";
        var show = SeedTvShow(podcast);
        PodcastBase? transient = null;
        _mocker.GetMock<IEpisodeProvider>()
            .Setup(x => x.GetEpisodes(It.IsAny<PodcastBase>(), It.IsAny<IEnumerable<Episode>>(), It.IsAny<IndexingContext>()))
            .Callback((PodcastBase p, IEnumerable<Episode> _, IndexingContext _) => transient = p)
            .ReturnsAsync([]);

        // Act
        await Sut.UpdateParents([show.Id], Context());

        // Assert
        transient.Should().NotBeNull();
        transient!.Id.Should().Be(show.Id);
        transient.YouTubeChannelId.Should().Be(podcast.YouTubeChannelId);
        transient.ReleaseAuthority.Should().Be(podcast.ReleaseAuthority);
        transient.EpisodeIncludeTitleRegex.Should().Be(podcast.EpisodeIncludeTitleRegex);
    }

    [Fact(DisplayName =
        "Catalogue parent indexing: the parent is never upserted in full; only the Indexer-owned fields it changed " +
        "(lastIndexed and the indexing flags discovery moved) are patched, because a curator edit, rename or removal " +
        "saved during the pass must not be overwritten by the pass's stale snapshot.")]
    public async Task only_indexer_owned_fields_that_changed_are_patched()
    {
        // Arrange
        var organisation = SeedOrganisation(AutoIndexedYouTubePodcast());
        organisation.Indexing!.YouTubePlaylistQueryIsExpensive = false;
        _mocker.GetMock<IEpisodeProvider>()
            .Setup(x => x.GetEpisodes(It.IsAny<PodcastBase>(), It.IsAny<IEnumerable<Episode>>(), It.IsAny<IndexingContext>()))
            .Callback((PodcastBase p, IEnumerable<Episode> _, IndexingContext _) => p.YouTubePlaylistQueryIsExpensive = true)
            .ReturnsAsync([]);

        // Act
        var success = await Sut.UpdateParents([organisation.Id], Context());

        // Assert
        success.Should().BeTrue();
        _mocker.GetMock<INewsOrganisationRepository>().Verify(x => x.Save(It.IsAny<NewsOrganisation>()), Times.Never);
        var patch = _organisationPatches.Should().ContainSingle().Subject.Patch;
        patch.LastIndexed.Should().NotBeNull();
        patch.LatestReleased.Should().BeNull();
        patch.ChangedIndexingProperties.Should().Equal("youTubePlaylistQueryIsExpensive");
        patch.Indexing.YouTubePlaylistQueryIsExpensive.Should().BeTrue();
    }

    [Fact(DisplayName =
        "Catalogue parent indexing: when a pass changes nothing on the parent (it did not complete, found nothing " +
        "new and moved no discovery flag), then the parent is not written at all, because an unchanged parent must " +
        "cost no Cosmos write.")]
    public async Task unchanged_parent_is_not_written()
    {
        // Arrange
        var show = SeedTvShow(AutoIndexedYouTubePodcast());
        _discovered = [_fixture.CreateYouTubeCatalogueEpisode()];
        _merge = (_, incoming) => new EpisodeMergeResult([], [], [], [incoming]);

        // Act
        await Sut.UpdateParents([show.Id], Context());

        // Assert
        _showPatches.Should().BeEmpty();
        _mocker.GetMock<ITvShowRepository>().Verify(x => x.Save(It.IsAny<TvShow>()), Times.Never);
    }

    [Fact(DisplayName =
        "Catalogue parent indexing: when the parent was deleted during the pass, then the pass still succeeds, " +
        "because the patch finding no document is not an indexing failure.")]
    public async Task parent_deleted_mid_pass_is_not_a_failure()
    {
        // Arrange
        var show = SeedTvShow(AutoIndexedYouTubePodcast());
        _mocker.GetMock<ITvShowRepository>()
            .Setup(x => x.PatchIndexerState(show.Id, It.IsAny<CatalogueParentIndexerPatch>()))
            .ReturnsAsync(false);

        // Act
        var success = await Sut.UpdateParents([show.Id], Context());

        // Assert
        success.Should().BeTrue();
    }

    [Fact(DisplayName =
        "Catalogue parent indexing: YouTube indexing hints the pass refreshed on the transient podcast are patched as " +
        "/indexing/youTubeIndexingHints alone, because they live in the parent's indexing block and only the indexer " +
        "writes them.")]
    public async Task refreshed_youtube_indexing_hints_are_patched()
    {
        // Arrange
        var organisation = SeedOrganisation(AutoIndexedYouTubePodcast());
        var hints = new YouTubeIndexingHints
        {
            PlaylistId = _fixture.CreateYouTubePlaylistId(),
            LastFullWalk = DomainTestFixture.UtcDaysAgo(0),
            PlaylistItemCount = 400
        };
        _mocker.GetMock<IEpisodeProvider>()
            .Setup(x => x.GetEpisodes(It.IsAny<PodcastBase>(), It.IsAny<IEnumerable<Episode>>(), It.IsAny<IndexingContext>()))
            .Callback((PodcastBase p, IEnumerable<Episode> _, IndexingContext _) => p.YouTubeIndexingHints = hints)
            .ReturnsAsync([]);

        // Act
        await Sut.UpdateParents([organisation.Id], Context());

        // Assert
        var patch = _organisationPatches.Should().ContainSingle().Subject.Patch;
        patch.ChangedIndexingProperties.Should().Equal("youTubeIndexingHints");
        patch.Indexing.YouTubeIndexingHints.Should().Be(hints);
    }

    [Fact(DisplayName =
        "Catalogue parent indexing: when a found episode fails to merge, the parent keeps its previous YouTube " +
        "indexing hints and the patch does not write them, so the next pass offers that episode again.")]
    public async Task failed_merge_keeps_previous_youtube_indexing_hints()
    {
        // Arrange
        var organisation = SeedOrganisation(AutoIndexedYouTubePodcast());
        var previous = new YouTubeIndexingHints
        {
            PlaylistId = _fixture.CreateYouTubePlaylistId(),
            LastFullWalk = DomainTestFixture.UtcDaysAgo(1),
            PlaylistItemCount = 400
        };
        organisation.Indexing!.YouTubeIndexingHints = previous.Copy();
        _discovered = [_fixture.CreateYouTubeCatalogueEpisode()];
        _merge = (_, incoming) => new EpisodeMergeResult([], [], [], [incoming]);
        _mocker.GetMock<IEpisodeProvider>()
            .Setup(x => x.GetEpisodes(It.IsAny<PodcastBase>(), It.IsAny<IEnumerable<Episode>>(), It.IsAny<IndexingContext>()))
            .Callback((PodcastBase p, IEnumerable<Episode> _, IndexingContext _) =>
                p.YouTubeIndexingHints = previous with { PlaylistItemCount = 401 })
            .ReturnsAsync(() => _discovered.ToList());

        // Act
        await Sut.UpdateParents([organisation.Id], Context());

        // Assert
        _organisationPatches.SelectMany(x => x.Patch.ChangedIndexingProperties)
            .Should().NotContain("youTubeIndexingHints");
    }

    private static readonly TimeSpan ShortDuration =
        PodcastUpdaterTestHarness.DefaultPostingCriteria.MinimumDuration - TimeSpan.FromSeconds(30);

    [Fact(DisplayName =
        "Catalogue parent indexing: when a news organisation has bypass-short-episodes saved on (the news creation " +
        "default) and a short video is found, then the report is saved and not ignored, and the pass does not write " +
        "the flag, because the stored value drives the check.")]
    public async Task news_organisation_saved_bypass_on_keeps_short_video()
    {
        // Arrange
        var organisation = SeedOrganisation(AutoIndexedYouTubePodcast());
        organisation.Indexing!.BypassShortEpisodeChecking = true;
        organisation.Indexing.MinimumDuration = null;
        var discovered = _fixture.CreateYouTubeCatalogueEpisode(b =>
            b.WithRelease(DomainTestFixture.UtcDateDaysAgo(1)).WithDuration(ShortDuration));
        _discovered = [discovered];

        // Act
        var success = await Sut.UpdateParents([organisation.Id], Context());

        // Assert
        success.Should().BeTrue();
        _savedReports.Should().ContainSingle().Which.Ignored.Should().BeFalse();
        _organisationPatches.SelectMany(x => x.Patch.ChangedIndexingProperties)
            .Should().NotContain("bypassShortEpisodeChecking");
        organisation.Indexing.BypassShortEpisodeChecking.Should().BeTrue();
    }

    [Fact(DisplayName =
        "Catalogue parent indexing: when a news organisation has bypass-short-episodes unset and the pass keeps short " +
        "items, then a short video is saved ignored and the flag is not written, because there is no read-time news " +
        "default (news organisations are saved with it on instead).")]
    public async Task news_organisation_unset_bypass_applies_short_episode_check()
    {
        // Arrange
        var organisation = SeedOrganisation(AutoIndexedYouTubePodcast());
        organisation.Indexing!.BypassShortEpisodeChecking = null;
        organisation.Indexing.MinimumDuration = null;
        _discovered = [_fixture.CreateYouTubeCatalogueEpisode(b =>
            b.WithRelease(DomainTestFixture.UtcDateDaysAgo(1)).WithDuration(ShortDuration))];

        // Act
        await Sut.UpdateParents([organisation.Id], Context() with { SkipShortEpisodes = false });

        // Assert
        _savedReports.Should().ContainSingle().Which.Ignored.Should().BeTrue();
        _organisationPatches.SelectMany(x => x.Patch.ChangedIndexingProperties)
            .Should().NotContain("bypassShortEpisodeChecking");
        organisation.Indexing.BypassShortEpisodeChecking.Should().BeNull();
    }

    [Fact(DisplayName =
        "Catalogue parent indexing: when a news organisation explicitly turns bypass-short-episodes off and the pass keeps " +
        "short items, then a short video is saved ignored, because a curator may switch the saved news default off.")]
    public async Task news_organisation_explicit_bypass_off_ignores_short_video()
    {
        // Arrange
        var organisation = SeedOrganisation(AutoIndexedYouTubePodcast());
        organisation.Indexing!.BypassShortEpisodeChecking = false;
        organisation.Indexing.MinimumDuration = null;
        _discovered = [_fixture.CreateYouTubeCatalogueEpisode(b =>
            b.WithRelease(DomainTestFixture.UtcDateDaysAgo(1)).WithDuration(ShortDuration))];

        // Act
        await Sut.UpdateParents([organisation.Id], Context() with { SkipShortEpisodes = false });

        // Assert
        _savedReports.Should().ContainSingle().Which.Ignored.Should().BeTrue();
    }

    [Fact(DisplayName =
        "Catalogue parent indexing: when a TV show leaves bypass-short-episodes unset and the pass keeps short items, " +
        "then a short video is saved ignored, because TV shows have no bypass default.")]
    public async Task tv_show_unset_bypass_applies_short_episode_check()
    {
        // Arrange
        var show = SeedTvShow(AutoIndexedYouTubePodcast());
        show.Indexing!.BypassShortEpisodeChecking = null;
        show.Indexing.MinimumDuration = null;
        _discovered = [_fixture.CreateYouTubeCatalogueEpisode(b =>
            b.WithRelease(DomainTestFixture.UtcDateDaysAgo(1)).WithDuration(ShortDuration))];

        // Act
        await Sut.UpdateParents([show.Id], Context() with { SkipShortEpisodes = false });

        // Assert
        _savedTvEpisodes.Should().ContainSingle().Which.Ignored.Should().BeTrue();
    }

    [Fact(DisplayName =
        "Catalogue parent indexing: when a parent has ignore-all-episodes set, then a new video is saved ignored, " +
        "because the flag must behave as it does for a podcast.")]
    public async Task ignore_all_episodes_saves_new_playables_ignored()
    {
        // Arrange
        var organisation = SeedOrganisation(AutoIndexedYouTubePodcast());
        organisation.Indexing!.IgnoreAllEpisodes = true;
        _discovered = [_fixture.CreateYouTubeCatalogueEpisode(b =>
            b.WithRelease(DomainTestFixture.UtcDateDaysAgo(1)).WithDuration(PostableDuration))];

        // Act
        await Sut.UpdateParents([organisation.Id], Context());

        // Assert
        _savedReports.Should().ContainSingle().Which.Ignored.Should().BeTrue();
    }

    [Fact(DisplayName =
        "Catalogue parent indexing: when a Removed parent has IndexRemoved and Index discovers a new playable, then " +
        "the saved playable is Removed by default, because IndexRemoved only keeps Cosmos fresh while new items stay " +
        "publicly excluded like the parent (#1606).")]
    public async Task index_removed_parent_saves_new_playables_removed()
    {
        // Arrange
        var organisation = SeedOrganisation(AutoIndexedYouTubePodcast());
        organisation.Removed = true;
        organisation.IndexRemoved = true;
        _discovered = [_fixture.CreateYouTubeCatalogueEpisode(b =>
            b.WithRelease(DomainTestFixture.UtcDateDaysAgo(1)).WithDuration(PostableDuration))];

        // Act
        await Sut.UpdateParents([organisation.Id], Context());

        // Assert
        _savedReports.Should().ContainSingle().Which.Removed.Should().BeTrue();
    }

    [Fact(DisplayName =
        "Catalogue parent indexing: when a news organisation is flagged always-promote-as-hero, then a new report from " +
        "this week is appended to the hero list after it is saved, and one older than the week window is not, " +
        "because the flag must behave as it does for a podcast.")]
    public async Task always_promote_as_hero_news_organisation_promotes_new_reports()
    {
        // Arrange
        var organisation = SeedOrganisation(AutoIndexedYouTubePodcast());
        organisation.Indexing!.AlwaysPromoteAsHero = true;
        var recent = _fixture.CreateYouTubeCatalogueEpisode(b =>
            b.WithRelease(DomainTestFixture.UtcDateDaysAgo(1)).WithDuration(PostableDuration));
        var old = _fixture.CreateYouTubeCatalogueEpisode(b =>
            b.WithRelease(DomainTestFixture.UtcDateDaysAgo(20)).WithDuration(PostableDuration));
        _discovered = [recent, old];
        IReadOnlyList<Guid>? promoted = null;
        _mocker.GetMock<IHeroEpisodePromoter>()
            .Setup(x => x.PromoteAsync(It.IsAny<IReadOnlyList<Guid>>(), It.IsAny<CancellationToken>()))
            .Callback((IReadOnlyList<Guid> ids, CancellationToken _) => promoted = ids)
            .Returns(Task.CompletedTask);

        // Act
        await Sut.UpdateParents([organisation.Id], Context());

        // Assert
        _savedReports.Select(x => x.Id).Should().BeEquivalentTo([recent.Id, old.Id]);
        promoted.Should().Equal(recent.Id);
    }

    [Fact(DisplayName =
        "Catalogue parent indexing: when a TV show is flagged always-promote-as-hero, then a new episode is appended to " +
        "the hero list, because TV shows have the same flag as podcasts.")]
    public async Task always_promote_as_hero_tv_show_promotes_new_episodes()
    {
        // Arrange
        var show = SeedTvShow(AutoIndexedYouTubePodcast());
        show.Indexing!.AlwaysPromoteAsHero = true;
        var discovered = _fixture.CreateYouTubeCatalogueEpisode(b =>
            b.WithRelease(DomainTestFixture.UtcDateDaysAgo(1)).WithDuration(PostableDuration));
        _discovered = [discovered];

        // Act
        await Sut.UpdateParents([show.Id], Context());

        // Assert
        _mocker.GetMock<IHeroEpisodePromoter>().Verify(
            x => x.PromoteAsync(
                It.Is<IReadOnlyList<Guid>>(ids => ids.SequenceEqual(new[] { discovered.Id })),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Theory(DisplayName =
        "Catalogue parent indexing: when a parent is not flagged always-promote-as-hero, or its new item is ignored " +
        "(ignore-all-episodes), then nothing is appended to the hero list, because hero promotion is opt-in and " +
        "never promotes ignored items.")]
    [InlineData(null, null)]
    [InlineData(false, null)]
    [InlineData(true, true)]
    public async Task no_hero_promotion_without_flag_or_for_ignored_items(bool? alwaysPromote, bool? ignoreAll)
    {
        // Arrange
        var organisation = SeedOrganisation(AutoIndexedYouTubePodcast());
        organisation.Indexing!.AlwaysPromoteAsHero = alwaysPromote;
        organisation.Indexing.IgnoreAllEpisodes = ignoreAll;
        _discovered = [_fixture.CreateYouTubeCatalogueEpisode(b =>
            b.WithRelease(DomainTestFixture.UtcDateDaysAgo(1)).WithDuration(PostableDuration))];

        // Act
        await Sut.UpdateParents([organisation.Id], Context());

        // Assert
        _savedReports.Should().ContainSingle();
        _mocker.GetMock<IHeroEpisodePromoter>().Verify(
            x => x.PromoteAsync(It.IsAny<IReadOnlyList<Guid>>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact(DisplayName =
        "On-demand parent index: when a curator indexes an auto-indexed TV show with a new video, then the video is " +
        "saved under the show, the show's indexer state is patched, and the saved episode is returned as changed, " +
        "because the API pushes exactly the changed items to search.")]
    public async Task index_parent_tv_show_returns_saved_episodes()
    {
        // Arrange
        var show = SeedTvShow(AutoIndexedYouTubePodcast());
        var discovered = _fixture.CreateYouTubeCatalogueEpisode(b => b.WithRelease(DomainTestFixture.UtcDateDaysAgo(1)).WithDuration(PostableDuration));
        _discovered = [discovered];

        // Act
        var result = await Sut.IndexParent(show, Context());

        // Assert
        result.Status.Should().Be(CatalogueParentIndexStatus.Indexed);
        result.Changed.Should().ContainSingle().Which.Id.Should().Be(discovered.Id);
        _savedTvEpisodes.Should().ContainSingle().Which.TvShowId.Should().Be(show.Id);
        _showPatches.Should().ContainSingle().Which.Id.Should().Be(show.Id);
    }

    [Fact(DisplayName =
        "On-demand parent index: when a curator indexes an auto-indexed news organisation with a new video, then it " +
        "is saved as a NewsReport and returned as changed, because news hubs index the same way as TV hubs.")]
    public async Task index_parent_news_organisation_returns_saved_reports()
    {
        // Arrange
        var organisation = SeedOrganisation(AutoIndexedYouTubePodcast());
        var discovered = _fixture.CreateYouTubeCatalogueEpisode(b => b.WithRelease(DomainTestFixture.UtcDateDaysAgo(1)).WithDuration(PostableDuration));
        _discovered = [discovered];

        // Act
        var result = await Sut.IndexParent(organisation, Context());

        // Assert
        result.Status.Should().Be(CatalogueParentIndexStatus.Indexed);
        result.Changed.Should().ContainSingle().Which.Should().BeOfType<NewsReport>()
            .Which.NewsOrganisationId.Should().Be(organisation.Id);
        _organisationPatches.Should().ContainSingle().Which.Id.Should().Be(organisation.Id);
        _savedTvEpisodes.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "On-demand parent index: when nothing new is found, then the result is Indexed with no changed items, " +
        "because an index that finds nothing has still succeeded.")]
    public async Task index_parent_with_nothing_new_is_indexed_with_no_changes()
    {
        // Arrange
        var show = SeedTvShow(AutoIndexedYouTubePodcast());
        _discovered = [];

        // Act
        var result = await Sut.IndexParent(show, Context());

        // Assert
        result.Status.Should().Be(CatalogueParentIndexStatus.Indexed);
        result.Changed.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "On-demand parent index: when the parent is neither a TV show nor a news organisation, then it throws and " +
        "discovery never runs, because only those two kinds have a hub page to index from.")]
    public async Task index_parent_of_another_kind_throws()
    {
        // Arrange
        var podcast = AutoIndexedYouTubePodcast();

        // Act
        var act = () => Sut.IndexParent(podcast, Context());

        // Assert
        await act.Should().ThrowAsync<ArgumentException>();
        _existingPassedToProvider.Should().BeNull();
    }

    [Fact(DisplayName =
        "On-demand parent index: a news organisation that shares its id with a TV show is indexed as news by the " +
        "route kind, and the re-read under the lease is of that kind only (#1402), never a TV-show lookup.")]
    public async Task index_parent_rereads_only_the_given_kind_under_the_lease()
    {
        // Arrange
        var organisation = SeedOrganisation(AutoIndexedYouTubePodcast());
        var discovered = _fixture.CreateYouTubeCatalogueEpisode(b => b.WithRelease(DomainTestFixture.UtcDateDaysAgo(1)).WithDuration(PostableDuration));
        _discovered = [discovered];

        // Act
        var result = await Sut.IndexParent(organisation, Context());

        // Assert
        result.Status.Should().Be(CatalogueParentIndexStatus.Indexed);
        _savedReports.Should().ContainSingle().Which.NewsOrganisationId.Should().Be(organisation.Id);
        _savedTvEpisodes.Should().BeEmpty();
        _mocker.GetMock<ITvShowRepository>().Verify(x => x.GetTvShow(It.IsAny<Guid>()), Times.Never);
        _mocker.GetMock<INewsOrganisationRepository>()
            .Verify(x => x.GetNewsOrganisation(organisation.Id), Times.Once);
    }

    [Fact(DisplayName =
        "On-demand parent index: when the parent is removed, then the result is NotIndexable and nothing is saved, " +
        "because the API answers 400 like a podcast that is not indexable.")]
    public async Task index_parent_removed_is_not_indexable()
    {
        // Arrange
        var show = SeedTvShow(AutoIndexedYouTubePodcast());
        show.Removed = true;
        _discovered = [_fixture.CreateYouTubeCatalogueEpisode(b => b.WithRelease(DomainTestFixture.UtcDateDaysAgo(1)).WithDuration(PostableDuration))];

        // Act
        var result = await Sut.IndexParent(show, Context());

        // Assert
        result.Status.Should().Be(CatalogueParentIndexStatus.NotIndexable);
        result.NotIndexableReason.Should().Be(CatalogueParentNotIndexableReason.Removed);
        _existingPassedToProvider.Should().BeNull();
        _savedTvEpisodes.Should().BeEmpty();
        _showPatches.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "On-demand parent index: when the news organisation is not auto-indexed and has no Spotify or Apple id, then " +
        "the result is NotIndexable with reason NotAutoIndexed and discovery never runs, because there is nothing to " +
        "discover or enrich from (#1400).")]
    public async Task index_parent_not_auto_indexed_without_audio_ids_is_not_auto_indexed()
    {
        // Arrange
        var podcast = AutoIndexedYouTubePodcast();
        podcast.IndexAllEpisodes = false;
        podcast.SpotifyId = string.Empty;
        podcast.AppleId = null;
        var organisation = SeedOrganisation(podcast);
        _discovered = [_fixture.CreateYouTubeCatalogueEpisode(b => b.WithRelease(DomainTestFixture.UtcDateDaysAgo(1)).WithDuration(PostableDuration))];

        // Act
        var result = await Sut.IndexParent(organisation, Context());

        // Assert
        result.Status.Should().Be(CatalogueParentIndexStatus.NotIndexable);
        result.NotIndexableReason.Should().Be(CatalogueParentNotIndexableReason.NotAutoIndexed);
        _existingPassedToProvider.Should().BeNull();
        _savedReports.Should().BeEmpty();
        _organisationPatches.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "On-demand parent index: when the podcast the organisation was migrated from still exists and is indexed, " +
        "then the result is SourcePodcastStillExists and nothing is saved, because indexing both would save each " +
        "video twice.")]
    public async Task index_parent_half_moved_is_refused()
    {
        // Arrange
        var source = AutoIndexedYouTubePodcast();
        var organisation = SeedOrganisation(source);
        _podcasts.Add(source);
        _discovered = [_fixture.CreateYouTubeCatalogueEpisode(b => b.WithRelease(DomainTestFixture.UtcDateDaysAgo(1)).WithDuration(PostableDuration))];

        // Act
        var result = await Sut.IndexParent(organisation, Context());

        // Assert
        result.Status.Should().Be(CatalogueParentIndexStatus.SourcePodcastStillExists);
        _savedReports.Should().BeEmpty();
        _organisationPatches.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "On-demand parent index: when elimination terms remove a stored report, then it is returned as changed and " +
        "marked removed, because the API must delete it from search straight away.")]
    public async Task index_parent_returns_term_removed_items()
    {
        // Arrange
        var podcast = AutoIndexedYouTubePodcast();
        var organisation = SeedOrganisation(podcast);
        var storedEpisode = _fixture.CreateStoredEpisodeWithYouTubeOnly(podcast, release: DomainTestFixture.UtcDateDaysAgo(5));
        _storedReports = [CatalogueParentKindMapper.ToNewsReport(storedEpisode, organisation)];
        _filter = episodes => new FilterResult(
            episodes.Where(x => x.Id == storedEpisode.Id).Select(x => new FilteredEpisode(x, ["term"])).ToList());

        // Act
        var result = await Sut.IndexParent(organisation, Context());

        // Assert
        result.Status.Should().Be(CatalogueParentIndexStatus.Indexed);
        var changed = result.Changed.Should().ContainSingle().Subject;
        changed.Id.Should().Be(storedEpisode.Id);
        changed.Removed.Should().BeTrue();
    }

    [Fact(DisplayName =
        "Hourly parent indexing is unchanged by on-demand index: an unknown id and a removed parent are still " +
        "skipped silently, the pass still reports success, and only the indexable parent is saved and patched.")]
    public async Task hourly_pass_behaviour_is_unchanged()
    {
        // Arrange
        var removed = SeedTvShow(AutoIndexedYouTubePodcast());
        removed.Removed = true;
        var indexable = SeedOrganisation(AutoIndexedYouTubePodcast());
        var unknownId = _fixture.CreateGuid();
        var discovered = _fixture.CreateYouTubeCatalogueEpisode(b => b.WithRelease(DomainTestFixture.UtcDateDaysAgo(1)).WithDuration(PostableDuration));
        _discovered = [discovered];

        // Act
        var success = await Sut.UpdateParents([unknownId, removed.Id, indexable.Id], Context());

        // Assert
        success.Should().BeTrue();
        _savedTvEpisodes.Should().BeEmpty();
        _showPatches.Should().BeEmpty();
        _savedReports.Should().ContainSingle().Which.Id.Should().Be(discovered.Id);
        _organisationPatches.Should().ContainSingle().Which.Id.Should().Be(indexable.Id);
    }

    [Fact(DisplayName =
        "Catalogue parent indexing: when a news organisation is deleted between the initial read and taking the " +
        "indexing lease, then nothing is indexed or saved and the lease is released, because the lease must not " +
        "index a stale in-memory parent into an orphaned partition (#1402).")]
    public async Task news_organisation_deleted_between_read_and_lease_is_skipped()
    {
        // Arrange
        var organisation = SeedOrganisation(AutoIndexedYouTubePodcast());
        _discovered = [_fixture.CreateYouTubeCatalogueEpisode(b =>
            b.WithRelease(DomainTestFixture.UtcDateDaysAgo(1)).WithDuration(PostableDuration))];
        _lockStore.AfterAcquire = id => _organisations.Remove(id);

        // Act
        var success = await Sut.UpdateParents([organisation.Id], Context());

        // Assert
        success.Should().BeTrue();
        _savedReports.Should().BeEmpty();
        _organisationPatches.Should().BeEmpty();
        _mocker.GetMock<IEpisodeProvider>().Verify(
            x => x.GetEpisodes(It.IsAny<PodcastBase>(), It.IsAny<IEnumerable<Episode>>(), It.IsAny<IndexingContext>()),
            Times.Never);
        await AssertLeaseReleased(organisation.Id);
    }

    [Fact(DisplayName =
        "Catalogue parent indexing: when a TV show is deleted between the initial read and taking the indexing " +
        "lease, then nothing is indexed or saved and the lease is released, because the same orphaned-partition " +
        "risk applies to both parent kinds (#1402).")]
    public async Task tv_show_deleted_between_read_and_lease_is_skipped()
    {
        // Arrange
        var show = SeedTvShow(AutoIndexedYouTubePodcast());
        _discovered = [_fixture.CreateYouTubeCatalogueEpisode(b =>
            b.WithRelease(DomainTestFixture.UtcDateDaysAgo(1)).WithDuration(PostableDuration))];
        _lockStore.AfterAcquire = id => _shows.Remove(id);

        // Act
        var success = await Sut.UpdateParents([show.Id], Context());

        // Assert
        success.Should().BeTrue();
        _savedTvEpisodes.Should().BeEmpty();
        _showPatches.Should().BeEmpty();
        _mocker.GetMock<IEpisodeProvider>().Verify(
            x => x.GetEpisodes(It.IsAny<PodcastBase>(), It.IsAny<IEnumerable<Episode>>(), It.IsAny<IndexingContext>()),
            Times.Never);
        await AssertLeaseReleased(show.Id);
    }

    [Fact(DisplayName =
        "Catalogue parent indexing: when a news organisation is flagged removed between the initial read and taking " +
        "the indexing lease, then nothing is indexed or saved and the lease is released, because a removed parent " +
        "is never indexed (#1402).")]
    public async Task news_organisation_removed_between_read_and_lease_is_skipped()
    {
        // Arrange
        var podcast = AutoIndexedYouTubePodcast();
        var organisation = SeedOrganisation(podcast);
        _discovered = [_fixture.CreateYouTubeCatalogueEpisode(b =>
            b.WithRelease(DomainTestFixture.UtcDateDaysAgo(1)).WithDuration(PostableDuration))];
        _lockStore.AfterAcquire = id =>
        {
            var removed = CatalogueParentKindMapper.ToNewsOrganisation(podcast);
            removed.Removed = true;
            _organisations[id] = removed;
        };

        // Act
        var success = await Sut.UpdateParents([organisation.Id], Context());

        // Assert
        success.Should().BeTrue();
        _savedReports.Should().BeEmpty();
        _organisationPatches.Should().BeEmpty();
        _mocker.GetMock<IEpisodeProvider>().Verify(
            x => x.GetEpisodes(It.IsAny<PodcastBase>(), It.IsAny<IEnumerable<Episode>>(), It.IsAny<IndexingContext>()),
            Times.Never);
        await AssertLeaseReleased(organisation.Id);
    }

    [Fact(DisplayName =
        "Catalogue parent indexing: when the news organisation document changes between the initial read and taking " +
        "the indexing lease, then the saved reports carry the re-read document's name, because the run must index " +
        "the document read under the lease, not the stale one (#1402).")]
    public async Task news_organisation_indexed_from_the_document_read_under_the_lease()
    {
        // Arrange
        var podcast = AutoIndexedYouTubePodcast();
        var organisation = SeedOrganisation(podcast);
        var liveName = _fixture.CreateTitleNotContainedIn(organisation.Name);
        _discovered = [_fixture.CreateYouTubeCatalogueEpisode(b =>
            b.WithRelease(DomainTestFixture.UtcDateDaysAgo(1)).WithDuration(PostableDuration))];
        _lockStore.AfterAcquire = id =>
        {
            var live = CatalogueParentKindMapper.ToNewsOrganisation(podcast);
            live.Name = liveName;
            _organisations[id] = live;
        };

        // Act
        var success = await Sut.UpdateParents([organisation.Id], Context());

        // Assert
        success.Should().BeTrue();
        var saved = _savedReports.Should().ContainSingle().Subject;
        saved.NewsOrganisationId.Should().Be(organisation.Id);
        saved.NewsOrganisationName.Should().Be(liveName);
    }

    [Fact(DisplayName =
        "On-demand parent index: when the TV show document changes between the curator's read and taking the " +
        "indexing lease, then the saved episodes carry the re-read document's name, because the run must index the " +
        "document read under the lease, not the stale one (#1402).")]
    public async Task index_parent_tv_show_indexed_from_the_document_read_under_the_lease()
    {
        // Arrange
        var podcast = AutoIndexedYouTubePodcast();
        var show = SeedTvShow(podcast);
        var liveName = _fixture.CreateTitleNotContainedIn(show.Name);
        _discovered = [_fixture.CreateYouTubeCatalogueEpisode(b =>
            b.WithRelease(DomainTestFixture.UtcDateDaysAgo(1)).WithDuration(PostableDuration))];
        _lockStore.AfterAcquire = id =>
        {
            var live = CatalogueParentKindMapper.ToTvShow(podcast);
            live.Name = liveName;
            _shows[id] = live;
        };

        // Act
        var result = await Sut.IndexParent(show, Context());

        // Assert
        result.Status.Should().Be(CatalogueParentIndexStatus.Indexed);
        _savedTvEpisodes.Should().ContainSingle().Which.TvShowName.Should().Be(liveName);
    }

    [Fact(DisplayName =
        "On-demand parent index: when the news organisation is deleted between the curator's read and taking the " +
        "indexing lease, then the result is NotFound (not Indexed), nothing is saved and the lease is released, " +
        "because the API must not report success or push a vanished parent to search (#1402).")]
    public async Task index_parent_deleted_under_the_lease_is_not_found()
    {
        // Arrange
        var organisation = SeedOrganisation(AutoIndexedYouTubePodcast());
        _discovered = [_fixture.CreateYouTubeCatalogueEpisode(b =>
            b.WithRelease(DomainTestFixture.UtcDateDaysAgo(1)).WithDuration(PostableDuration))];
        _lockStore.AfterAcquire = id => _organisations.Remove(id);

        // Act
        var result = await Sut.IndexParent(organisation, Context());

        // Assert
        result.Status.Should().Be(CatalogueParentIndexStatus.NotFound);
        result.Changed.Should().BeEmpty();
        _savedReports.Should().BeEmpty();
        _organisationPatches.Should().BeEmpty();
        await AssertLeaseReleased(organisation.Id);
    }

    [Fact(DisplayName =
        "On-demand parent index: when the TV show is flagged removed between the curator's read and taking the " +
        "indexing lease, then the result is NotIndexable with reason Removed (as for a show removed before the " +
        "lease), nothing is saved and the lease is released, because a removed parent is never indexed (#1402).")]
    public async Task index_parent_removed_under_the_lease_is_not_indexable()
    {
        // Arrange
        var podcast = AutoIndexedYouTubePodcast();
        var show = SeedTvShow(podcast);
        _discovered = [_fixture.CreateYouTubeCatalogueEpisode(b =>
            b.WithRelease(DomainTestFixture.UtcDateDaysAgo(1)).WithDuration(PostableDuration))];
        _lockStore.AfterAcquire = id =>
        {
            var removed = CatalogueParentKindMapper.ToTvShow(podcast);
            removed.Removed = true;
            _shows[id] = removed;
        };

        // Act
        var result = await Sut.IndexParent(show, Context());

        // Assert
        result.Status.Should().Be(CatalogueParentIndexStatus.NotIndexable);
        result.NotIndexableReason.Should().Be(CatalogueParentNotIndexableReason.Removed);
        _savedTvEpisodes.Should().BeEmpty();
        _showPatches.Should().BeEmpty();
        await AssertLeaseReleased(show.Id);
    }

    [Fact(DisplayName =
        "Catalogue parent indexing: when a TV show is turned off auto-indexing between the initial read and taking " +
        "the indexing lease, then nothing is discovered or saved and the lease is released, because the hourly pass " +
        "must re-evaluate IsIndexable on the live document under the lease (#1566).")]
    public async Task tv_show_auto_index_cleared_under_the_lease_is_skipped_hourly()
    {
        // Arrange
        var podcast = AutoIndexedYouTubePodcast();
        var show = SeedTvShow(podcast);
        _discovered = [_fixture.CreateYouTubeCatalogueEpisode(b =>
            b.WithRelease(DomainTestFixture.UtcDateDaysAgo(1)).WithDuration(PostableDuration))];
        _lockStore.AfterAcquire = id =>
        {
            var live = CatalogueParentKindMapper.ToTvShow(podcast);
            live.Indexing!.IndexAllEpisodes = false;
            live.Indexing.EpisodeIncludeTitleRegex = null;
            _shows[id] = live;
        };

        // Act
        var success = await Sut.UpdateParents([show.Id], Context());

        // Assert
        success.Should().BeTrue();
        _savedTvEpisodes.Should().BeEmpty();
        _showPatches.Should().BeEmpty();
        _mocker.GetMock<IEpisodeProvider>().Verify(
            x => x.GetEpisodes(It.IsAny<PodcastBase>(), It.IsAny<IEnumerable<Episode>>(), It.IsAny<IndexingContext>()),
            Times.Never);
        await AssertLeaseReleased(show.Id);
    }

    [Fact(DisplayName =
        "On-demand parent index: when a news organisation loses auto-indexing and has no Spotify or Apple id " +
        "between the curator's read and the lease, then the result is NotIndexable with reason NotAutoIndexed, " +
        "nothing is saved and the lease is released, because enrichOnly is recomputed on the live document (#1566).")]
    public async Task index_parent_not_auto_indexed_without_audio_under_the_lease_is_not_indexable()
    {
        // Arrange
        var podcast = AutoIndexedYouTubePodcast();
        podcast.SpotifyId = string.Empty;
        podcast.AppleId = null;
        var organisation = SeedOrganisation(podcast);
        _discovered = [_fixture.CreateYouTubeCatalogueEpisode(b =>
            b.WithRelease(DomainTestFixture.UtcDateDaysAgo(1)).WithDuration(PostableDuration))];
        _lockStore.AfterAcquire = id =>
        {
            var live = CatalogueParentKindMapper.ToNewsOrganisation(podcast);
            live.Indexing!.IndexAllEpisodes = false;
            live.Indexing.EpisodeIncludeTitleRegex = null;
            live.Indexing.SpotifyId = null;
            live.Indexing.AppleId = null;
            _organisations[id] = live;
        };

        // Act
        var result = await Sut.IndexParent(organisation, Context());

        // Assert
        result.Status.Should().Be(CatalogueParentIndexStatus.NotIndexable);
        result.NotIndexableReason.Should().Be(CatalogueParentNotIndexableReason.NotAutoIndexed);
        _savedReports.Should().BeEmpty();
        _organisationPatches.Should().BeEmpty();
        _mocker.GetMock<IEpisodeProvider>().Verify(
            x => x.GetEpisodes(It.IsAny<PodcastBase>(), It.IsAny<IEnumerable<Episode>>(), It.IsAny<IndexingContext>()),
            Times.Never);
        await AssertLeaseReleased(organisation.Id);
    }

    [Fact(DisplayName =
        "On-demand parent index: when a news organisation loses auto-indexing between the curator's read and the " +
        "lease but still has a Spotify id, then the result is EnrichOnly with NothingToEnrich, discovery never " +
        "runs and the lease is released, because the residual under-lease race must flip to enrich-only not full " +
        "discovery (#1566).")]
    public async Task index_parent_auto_index_cleared_under_lease_with_spotify_is_enrich_only()
    {
        // Arrange
        var podcast = AutoIndexedYouTubePodcast();
        podcast.SpotifyId = _fixture.CreateSpotifyId();
        podcast.AppleId = null;
        var organisation = SeedOrganisation(podcast);
        _discovered = [_fixture.CreateYouTubeCatalogueEpisode(b =>
            b.WithRelease(DomainTestFixture.UtcDateDaysAgo(1)).WithDuration(PostableDuration))];
        _lockStore.AfterAcquire = id =>
        {
            var live = CatalogueParentKindMapper.ToNewsOrganisation(podcast);
            live.Indexing!.IndexAllEpisodes = false;
            live.Indexing.EpisodeIncludeTitleRegex = null;
            _organisations[id] = live;
        };

        // Act
        var result = await Sut.IndexParent(organisation, Context());

        // Assert
        result.Status.Should().Be(CatalogueParentIndexStatus.NothingToEnrich);
        result.EnrichOnly.Should().BeTrue();
        _savedReports.Should().BeEmpty();
        _organisationPatches.Should().BeEmpty();
        _mocker.GetMock<IEpisodeProvider>().Verify(
            x => x.GetEpisodes(It.IsAny<PodcastBase>(), It.IsAny<IEnumerable<Episode>>(), It.IsAny<IndexingContext>()),
            Times.Never);
        await AssertLeaseReleased(organisation.Id);
    }

    [Fact(DisplayName =
        "On-demand parent index: when a same-id auto-indexed podcast appears between the curator's read and the " +
        "lease, then the result is SourcePodcastStillExists, nothing is saved and the lease is released, because " +
        "the under-lease re-check must refuse a parent that would double-index with the podcast pass (#1566).")]
    public async Task index_parent_source_podcast_appears_under_the_lease_is_refused()
    {
        // Arrange
        var source = AutoIndexedYouTubePodcast();
        var organisation = SeedOrganisation(source);
        _discovered = [_fixture.CreateYouTubeCatalogueEpisode(b =>
            b.WithRelease(DomainTestFixture.UtcDateDaysAgo(1)).WithDuration(PostableDuration))];
        _lockStore.AfterAcquire = _ => _podcasts.Add(source);

        // Act
        var result = await Sut.IndexParent(organisation, Context());

        // Assert
        result.Status.Should().Be(CatalogueParentIndexStatus.SourcePodcastStillExists);
        _savedReports.Should().BeEmpty();
        _organisationPatches.Should().BeEmpty();
        _mocker.GetMock<IEpisodeProvider>().Verify(
            x => x.GetEpisodes(It.IsAny<PodcastBase>(), It.IsAny<IEnumerable<Episode>>(), It.IsAny<IndexingContext>()),
            Times.Never);
        await AssertLeaseReleased(organisation.Id);
    }

    private async Task AssertLeaseReleased(Guid parentId)
    {
        _lockStore.Inner.IsHeld(parentId).Should().BeFalse("the skip returns inside the lease's try block");
        var reacquired = await _lockStore.Inner.TryAcquire(
            parentId, DateTime.UtcNow, CatalogueParentsUpdater.IndexingLockStaleAfter);
        reacquired.Held.Should().BeTrue("a released lease can be taken again straight away");
    }

    /// <summary>
    /// Wraps the in-memory lease store so a test can model the interleaving of a curator's DELETE with the lease:
    /// <see cref="AfterAcquire"/> runs once the lease has been taken, before the updater re-reads the parent.
    /// </summary>
    private sealed class InterceptingLockStore(InMemoryParentIndexingLockStore inner) : IParentIndexingLockStore
    {
        public InMemoryParentIndexingLockStore Inner { get; } = inner;

        public Action<Guid>? AfterAcquire { get; set; }

        public async Task<ParentIndexingLockAcquisition> TryAcquire(
            Guid parentId, DateTime nowUtc, TimeSpan staleAfter, string? source = null)
        {
            var acquisition = await Inner.TryAcquire(parentId, nowUtc, staleAfter, source);
            if (acquisition.Held)
            {
                AfterAcquire?.Invoke(parentId);
            }

            return acquisition;
        }

        public Task<ParentIndexingLockHandle?> Renew(ParentIndexingLockHandle handle, DateTime nowUtc) =>
            Inner.Renew(handle, nowUtc);

        public Task Release(ParentIndexingLockHandle handle) => Inner.Release(handle);

        public Task<ParentIndexingLock?> TryGet(Guid parentId) => Inner.TryGet(parentId);
    }


    [Fact(DisplayName =
        "Catalogue parent indexing never replaces a news report's year-only release, even when enrichment brings " +
        "the upload time of the video (#2024).")]
    public async Task merged_news_report_keeps_its_year_only_release()
    {
        // Arrange
        var podcast = AutoIndexedYouTubePodcast();
        var organisation = SeedOrganisation(podcast);
        var storedEpisode = _fixture.CreateStoredEpisodeWithYouTubeOnly(podcast, release: DomainTestFixture.UtcDateDaysAgo(5));
        var stored = CatalogueParentKindMapper.ToNewsReport(storedEpisode, organisation);
        var year = DomainTestFixture.UtcDateDaysAgo(3650).Year;
        stored.SetRelease(CatalogueRelease.FromYear(year));
        _storedReports = [stored];
        _merge = (existing, _) =>
        {
            existing[0].ReleaseUtc = DomainTestFixture.UtcDateDaysAgo(5).AddHours(9);
            return new EpisodeMergeResult(existing, [], [(existing[0], existing[0])], []);
        };

        // Act
        await Sut.UpdateParents([organisation.Id], Context());

        // Assert
        var saved = _savedReports.Should().ContainSingle().Subject;
        saved.Release!.Precision.Should().Be(CatalogueReleasePrecision.Year);
        saved.Release.Year.Should().Be(year);
    }
}
