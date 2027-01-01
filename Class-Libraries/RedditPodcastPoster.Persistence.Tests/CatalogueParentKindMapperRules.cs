using System.Text.Json;
using FluentAssertions;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Models.Cosmos;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.Films;
using RedditPodcastPoster.Models.Podcasts;

namespace RedditPodcastPoster.Persistence.Tests;

public class CatalogueParentKindMapperRules
{
    private readonly DomainTestFixture _fixture = new();

    [Fact(DisplayName =
        "An episode mapped to a TV episode, news report or film keeps the episode _ts, so a move's D1 push is not " +
        "older than the row it replaces and dropped as stale (#2132, #1875).")]
    public void mappers_keep_source_timestamp()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast();
        var episode = _fixture.CreateStoredEpisodeWithYouTubeOnly(podcast);
        episode.Timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var show = CatalogueParentKindMapper.ToTvShow(podcast);
        var organisation = CatalogueParentKindMapper.ToNewsOrganisation(podcast);

        // Act
        var timestamps = new[]
        {
            CatalogueParentKindMapper.ToTvShowEpisode(episode, show).Timestamp,
            CatalogueParentKindMapper.ToNewsReport(episode, organisation).Timestamp,
            CatalogueParentKindMapper.ToFilm(podcast, episode).Timestamp
        };

        // Assert
        timestamps.Should().AllBeEquivalentTo(episode.Timestamp);
    }

    [Fact(DisplayName =
        "Mapping a podcast to a TV show keeps the podcast id as the TV show id and does not mint a new guid.")]
    public void tv_show_keeps_podcast_id()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast(p =>
        {
            p.Name = _fixture.CreateTitle();
            p.TwitterHandle = _fixture.Create<string>();
        });

        // Act
        var show = CatalogueParentKindMapper.ToTvShow(podcast);

        // Assert
        show.Id.Should().Be(podcast.Id);
        show.Name.Should().Be(podcast.Name);
        show.ModelType.Should().Be(ModelType.TvShow);
        show.TwitterHandle.Should().Be(podcast.TwitterHandle);
        show.FileKey.Should().Be(FileKeyFactory.GetTvShowFileKey(podcast.Name));
    }

    [Fact(DisplayName =
        "Mapping an episode to a TV episode, news report or film copies every services url and image, so cover art comes over from the episode.")]
    public void mappers_copy_service_urls_and_images()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast();
        var episode = _fixture.CreateStoredEpisodeWithYouTubeOnly(podcast);
        var spotifyUrl = _fixture.Create<Uri>();
        var spotifyImage = _fixture.Create<Uri>();
        var youTubeImage = _fixture.Create<Uri>();
        EpisodeServicePresence.Upsert(episode, ServiceKeys.Spotify, spotifyUrl, spotifyImage);
        EpisodeServicePresence.Upsert(episode, ServiceKeys.YouTube, null, youTubeImage);
        var show = CatalogueParentKindMapper.ToTvShow(podcast);
        var organisation = CatalogueParentKindMapper.ToNewsOrganisation(podcast);

        // Act
        var services = new[]
        {
            CatalogueParentKindMapper.ToTvShowEpisode(episode, show).Services,
            CatalogueParentKindMapper.ToNewsReport(episode, organisation).Services,
            CatalogueParentKindMapper.ToFilm(podcast, episode).Services
        };

        // Assert
        services.Should().OnlyContain(item =>
            item![ServiceKeys.Spotify].Url == spotifyUrl &&
            item[ServiceKeys.Spotify].Image == spotifyImage &&
            item[ServiceKeys.YouTube].Url == episode.Services![ServiceKeys.YouTube].Url &&
            item[ServiceKeys.YouTube].Image == youTubeImage);
    }

    [Fact(DisplayName =
        "After Move, mapped TV episode, news report, and film carry the source episode's compact YouTubeId " +
        "so sibling Azure Search datasources can project youtubeId for Watch without nested ids.")]
    public void mappers_set_compact_youtube_id_from_source_episode()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast();
        var episode = _fixture.CreateStoredEpisodeWithYouTubeOnly(podcast);
        var expectedYouTubeId = EpisodeServicePresence.YouTubeEpisodeId(episode);
        var show = CatalogueParentKindMapper.ToTvShow(podcast);
        var organisation = CatalogueParentKindMapper.ToNewsOrganisation(podcast);

        // Act
        var tv = CatalogueParentKindMapper.ToTvShowEpisode(episode, show);
        var news = CatalogueParentKindMapper.ToNewsReport(episode, organisation);
        var film = CatalogueParentKindMapper.ToFilm(podcast, episode);

        // Assert
        expectedYouTubeId.Should().NotBeNullOrWhiteSpace();
        tv.YouTubeId.Should().Be(expectedYouTubeId);
        news.YouTubeId.Should().Be(expectedYouTubeId);
        film.YouTubeId.Should().Be(expectedYouTubeId);
    }
    [Fact(DisplayName =
        "When a source episode's nested ids.youtube disagrees with its services.youtube.url, mapped TV episode, " +
        "news report and film take the id from the url, because url wins on create exactly as on merge and backfill.")]
    public void mappers_prefer_url_over_nested_youtube_id()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast();
        var episode = _fixture.CreateStoredEpisodeWithYouTubeOnly(podcast);
        var urlId = _fixture.CreateYouTubeId();
        EpisodeServicePresence.Upsert(episode, ServiceKeys.YouTube, _fixture.DefaultYouTubeUrl(urlId), null);
        EpisodeServicePresence.SetYouTubeIdentity(episode, _fixture.CreateYouTubeId());
        var show = CatalogueParentKindMapper.ToTvShow(podcast);
        var organisation = CatalogueParentKindMapper.ToNewsOrganisation(podcast);

        // Act
        var tv = CatalogueParentKindMapper.ToTvShowEpisode(episode, show);
        var news = CatalogueParentKindMapper.ToNewsReport(episode, organisation);
        var film = CatalogueParentKindMapper.ToFilm(podcast, episode);

        // Assert
        episode.Ids!.YouTube.Should().NotBe(urlId);
        tv.YouTubeId.Should().Be(urlId);
        news.YouTubeId.Should().Be(urlId);
        film.YouTubeId.Should().Be(urlId);
    }

    [Fact(DisplayName =
        "Mapping a podcast to a TV show names the show and its file key after the podcast's own trimmed name, " +
        "because no curator rename list applies once the migration-era lists are retired.")]
    public void tv_show_keeps_podcast_name()
    {
        // Arrange
        var name = _fixture.CreateTitle();
        var podcast = _fixture.CreatePodcast(p => p.Name = $"  {name}  ");

        // Act
        var show = CatalogueParentKindMapper.ToTvShow(podcast);
        var episode = _fixture.CreateStoredEpisodeWithYouTubeOnly(podcast);
        var playable = CatalogueParentKindMapper.ToTvShowEpisode(episode, show);

        // Assert
        show.Name.Should().Be(name);
        show.FileKey.Should().Be(FileKeyFactory.GetTvShowFileKey(name));
        playable.TvShowName.Should().Be(name);
    }

    [Fact(DisplayName =
        "Mapping a podcast to a news organisation keeps the podcast id as the news organisation id.")]
    public void news_organisation_keeps_podcast_id()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast();

        // Act
        var organisation = CatalogueParentKindMapper.ToNewsOrganisation(podcast);

        // Assert
        organisation.Id.Should().Be(podcast.Id);
        organisation.Name.Should().Be(podcast.Name);
        organisation.ModelType.Should().Be(ModelType.NewsOrganisation);
        organisation.FileKey.Should().Be(FileKeyFactory.GetNewsOrganisationFileKey(podcast.Name));
    }

    [Fact(DisplayName =
        "Mapping a podcast to a news organisation names the organisation and its file key after the podcast's own " +
        "trimmed name, because no curator channel-alias list applies once the migration-era lists are retired.")]
    public void news_organisation_keeps_podcast_name()
    {
        // Arrange
        var name = _fixture.CreateTitle();
        var podcast = _fixture.CreatePodcast(p => p.Name = $"  {name}  ");

        // Act
        var organisation = CatalogueParentKindMapper.ToNewsOrganisation(podcast);
        var episode = _fixture.CreateStoredEpisodeWithYouTubeOnly(podcast);
        var report = CatalogueParentKindMapper.ToNewsReport(episode, organisation);

        // Assert
        organisation.Id.Should().Be(podcast.Id);
        organisation.Name.Should().Be(name);
        organisation.FileKey.Should().Be(FileKeyFactory.GetNewsOrganisationFileKey(name));
        report.NewsOrganisationName.Should().Be(name);
    }

    [Fact(DisplayName =
        "Mapping an episode to a TV-show episode keeps the episode id and parents it to the TV show id.")]
    public void tv_show_episode_keeps_episode_id()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast();
        var episode = _fixture.CreateStoredEpisodeWithYouTubeOnly(podcast);
        var show = CatalogueParentKindMapper.ToTvShow(podcast);

        // Act
        var playable = CatalogueParentKindMapper.ToTvShowEpisode(episode, show);

        // Assert
        playable.Id.Should().Be(episode.Id);
        playable.TvShowId.Should().Be(podcast.Id);
        playable.TvShowName.Should().Be(podcast.Name.Trim());
        playable.Title.Should().Be(episode.Title);
        playable.ModelType.Should().Be(ModelType.TvShowEpisode);
        playable.Services.Should().NotBeNull();
        playable.Services!.ContainsKey(ServiceKeys.YouTube).Should().BeTrue();
        playable.ImdbId.Should().BeNull();
        playable.TvdbId.Should().BeNull();
    }

    [Fact(DisplayName =
        "Mapping an episode to a TV-show episode does not copy the parent's IMDb or TheTVDB ids, " +
        "because episode identity ids are per playable and must be set by the curator.")]
    public void tv_show_episode_does_not_inherit_parent_canonical_ids()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast();
        var episode = _fixture.CreateStoredEpisodeWithYouTubeOnly(podcast);
        var show = CatalogueParentKindMapper.ToTvShow(podcast);
        show.ImdbId = _fixture.CreateImdbId();
        show.TvdbId = _fixture.CreateTvdbId();

        // Act
        var playable = CatalogueParentKindMapper.ToTvShowEpisode(episode, show);

        // Assert
        show.ImdbId.Should().NotBeNull();
        show.TvdbId.Should().NotBeNull();
        playable.ImdbId.Should().BeNull();
        playable.TvdbId.Should().BeNull();
    }

    [Fact(DisplayName =
        "Mapping an episode to a news report keeps the episode id and parents it to the news organisation id.")]
    public void news_report_keeps_episode_id()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast();
        var episode = _fixture.CreateStoredEpisodeWithYouTubeOnly(podcast);
        var organisation = CatalogueParentKindMapper.ToNewsOrganisation(podcast);

        // Act
        var report = CatalogueParentKindMapper.ToNewsReport(episode, organisation);

        // Assert
        report.Id.Should().Be(episode.Id);
        report.NewsOrganisationId.Should().Be(podcast.Id);
        report.NewsOrganisationName.Should().Be(podcast.Name.Trim());
        report.ModelType.Should().Be(ModelType.NewsReport);
    }

    [Fact(DisplayName =
        "CatalogueParentKind lists only TvShow, NewsOrganisation, NewsShow and NewsPodcast; Film is not a parent transfer target.")]
    public void parent_kind_enum_excludes_film()
    {
        // Arrange
        var names = Enum.GetNames<CatalogueParentKind>();

        // Act
        var values = Enum.GetValues<CatalogueParentKind>();

        // Assert
        names.Should().BeEquivalentTo([
            nameof(CatalogueParentKind.TvShow),
            nameof(CatalogueParentKind.NewsOrganisation),
            nameof(CatalogueParentKind.NewsShow),
            nameof(CatalogueParentKind.NewsPodcast)]);
        values.Should().HaveCount(4);
        values.Should().Contain(CatalogueParentKind.TvShow);
        values.Should().Contain(CatalogueParentKind.NewsOrganisation);
        values.Should().Contain(CatalogueParentKind.NewsShow);
        names.Should().NotContain("Film");
    }

    [Fact(DisplayName =
        "Mapping a stored episode whose Language is null keeps Language null on the TV and news playables and SetRelease keeps Release and ReleaseSort in sync, because null is English and must not inherit publisher language.")]
    public void playable_language_null_stays_null_and_set_release_syncs_sort()
    {
        // Arrange
        var publisherLanguage = _fixture.Create<string>();
        var podcast = _fixture.CreatePodcast(p => p.Language = publisherLanguage);
        var episode = _fixture.CreateStoredEpisodeWithYouTubeOnly(podcast);
        episode.Language = null;
        var show = CatalogueParentKindMapper.ToTvShow(podcast);
        var organisation = CatalogueParentKindMapper.ToNewsOrganisation(podcast);

        // Act
        var tvPlayable = CatalogueParentKindMapper.ToTvShowEpisode(episode, show);
        var newsPlayable = CatalogueParentKindMapper.ToNewsReport(episode, organisation);

        // Assert
        publisherLanguage.Should().NotBeNullOrWhiteSpace();
        tvPlayable.Language.Should().BeNull();
        newsPlayable.Language.Should().BeNull();
        tvPlayable.Release.Should().Be(episode.Release);
        tvPlayable.ReleaseSort.Should().Be(episode.ReleaseSort);
        newsPlayable.ReleaseSort.Should().Be(episode.ReleaseSort);
        newsPlayable.Release.Should().Be(episode.Release);
    }

    [Fact(DisplayName =
        "Mapping a one-off episode to a Film keeps the episode id, uses the episode title as the Film name, " +
        "and does not use the podcast id as a parent, because Film has no parent.")]
    public void film_keeps_episode_id_and_is_not_parented()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast();
        var episode = _fixture.CreateStoredEpisodeWithYouTubeOnly(podcast);

        // Act
        var film = CatalogueParentKindMapper.ToFilm(podcast, episode);

        // Assert
        film.Id.Should().Be(episode.Id);
        film.Id.Should().NotBe(podcast.Id);
        film.Name.Should().Be(episode.Title);
        film.Description.Should().Be(episode.Description);
        film.ModelType.Should().Be(ModelType.Film);
        film.FileKey.Should().Be(FileKeyFactory.GetFilmFileKey(episode.Title));
        film.Services.Should().NotBeNull();
        film.Services!.ContainsKey(ServiceKeys.YouTube).Should().BeTrue();
    }

    [Fact(DisplayName =
        "Mapping a Film keeps Language null when the episode Language is null, " +
        "because null is English and must not inherit the podcast language.")]
    public void film_language_null_stays_null()
    {
        // Arrange
        var publisherLanguage = _fixture.Create<string>();
        var podcast = _fixture.CreatePodcast(p => p.Language = publisherLanguage);
        var episode = _fixture.CreateStoredEpisodeWithYouTubeOnly(podcast);
        episode.Language = null;

        // Act
        var film = CatalogueParentKindMapper.ToFilm(podcast, episode);

        // Assert
        publisherLanguage.Should().NotBeNullOrWhiteSpace();
        film.Language.Should().BeNull();
        film.ReleaseSort.Should().Be(episode.ReleaseSort);
    }

    [Fact(DisplayName =
        "Mapping a podcast to a TV show or news organisation keeps its episode-discovery settings under indexing, " +
        "because the hourly indexer must keep finding new playables for migrated parents.")]
    public void parents_keep_discovery_settings()
    {
        // Arrange
        var podcast = _fixture.CreateYouTubeReleaseAuthorityPodcast(_fixture.CreateYouTubeChannelId(), 0);
        podcast.IndexAllEpisodes = true;
        podcast.YouTubePlaylistId = _fixture.CreateYouTubePlaylistId();
        podcast.EpisodeIncludeTitleRegex = _fixture.Create<string>();
        podcast.MinimumDuration = _fixture.CreateDuration();

        // Act
        var show = CatalogueParentKindMapper.ToTvShow(podcast);
        var organisation = CatalogueParentKindMapper.ToNewsOrganisation(podcast);

        // Assert
        foreach (var indexing in new[] { show.Indexing, organisation.Indexing })
        {
            indexing.Should().NotBeNull();
            indexing!.IsAutoIndexed.Should().BeTrue();
            indexing.YouTubeChannelId.Should().Be(podcast.YouTubeChannelId);
            indexing.YouTubePlaylistId.Should().Be(podcast.YouTubePlaylistId);
            indexing.ReleaseAuthority.Should().Be(podcast.ReleaseAuthority);
            indexing.EpisodeIncludeTitleRegex.Should().Be(podcast.EpisodeIncludeTitleRegex);
            indexing.MinimumDuration.Should().Be(podcast.MinimumDuration);
        }
    }

    [Fact(DisplayName =
        "A parent's indexing settings round-trip through JSON with the podcast wire names under indexing, and a " +
        "transient podcast built from them has the parent's id, because Cosmos stores them and discovery reads them.")]
    public void indexing_settings_round_trip_and_build_a_transient_podcast()
    {
        // Arrange
        var podcast = _fixture.CreateYouTubeReleaseAuthorityPodcast(_fixture.CreateYouTubeChannelId(), 0);
        podcast.IndexAllEpisodes = true;
        var show = CatalogueParentKindMapper.ToTvShow(podcast);

        // Act
        var json = JsonSerializer.Serialize(show);
        var restored = JsonSerializer.Deserialize<RedditPodcastPoster.Models.TvShows.TvShow>(json)!;
        var transient = restored.Indexing!.ToTransientPodcast(restored);

        // Assert
        using var document = JsonDocument.Parse(json);
        document.RootElement.GetProperty("indexing").GetProperty("youTubeChannelId").GetString()
            .Should().Be(podcast.YouTubeChannelId);
        document.RootElement.GetProperty("indexing").GetProperty("indexAllEpisodes").GetBoolean().Should().BeTrue();
        transient.Id.Should().Be(show.Id);
        transient.Name.Should().Be(show.Name);
        transient.YouTubeChannelId.Should().Be(podcast.YouTubeChannelId);
        transient.IndexAllEpisodes.Should().BeTrue();
    }

    [Fact(DisplayName =
        "Mapping a news report to a TV episode keeps the report id, title, release, services, YouTube id and posted state and takes the show's id and name (#1368).")]
    public void news_report_to_tv_episode_keeps_report_fields()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast();
        var organisation = new RedditPodcastPoster.Models.News.NewsOrganisation(_fixture.CreateTitle())
            { Id = _fixture.CreateGuid() };
        var report = CatalogueParentKindMapper.ToNewsReport(
            _fixture.CreateStoredEpisodeWithYouTubeOnly(podcast), organisation);
        report.Posted = true;
        report.YouTubeId = _fixture.CreateYouTubeId();
        var show = new RedditPodcastPoster.Models.TvShows.TvShow(_fixture.CreateTitle()) { Id = _fixture.CreateGuid() };

        // Act
        var episode = CatalogueParentKindMapper.ToTvShowEpisode(report, show);

        // Assert
        episode.Id.Should().Be(report.Id);
        episode.ModelType.Should().Be(ModelType.TvShowEpisode);
        episode.TvShowId.Should().Be(show.Id);
        episode.TvShowName.Should().Be(show.Name);
        episode.Title.Should().Be(report.Title);
        episode.Release.Should().Be(report.Release);
        episode.Posted.Should().BeTrue();
        episode.YouTubeId.Should().Be(report.YouTubeId);
        episode.Services.Should().BeEquivalentTo(report.Services);
        episode.Services.Should().NotBeSameAs(report.Services);
    }

    [Fact(DisplayName =
        "Mapping a news report to a film keeps the report id, title, release, services and YouTube id, and takes publisher social fields from the news organisation (#1368).")]
    public void news_report_to_film_keeps_report_fields_and_organisation_publisher()
    {
        // Arrange
        var podcast = _fixture.CreatePodcast();
        var organisation = new RedditPodcastPoster.Models.News.NewsOrganisation(_fixture.CreateTitle())
        {
            Id = _fixture.CreateGuid(),
            PublisherName = _fixture.Create<string>(),
            TwitterHandle = _fixture.Create<string>(),
            HashTag = _fixture.Create<string>()
        };
        var report = CatalogueParentKindMapper.ToNewsReport(
            _fixture.CreateStoredEpisodeWithYouTubeOnly(podcast), organisation);
        report.YouTubeId = _fixture.CreateYouTubeId();
        report.HashTag = null;

        // Act
        var film = CatalogueParentKindMapper.ToFilm(organisation, report);

        // Assert
        film.Id.Should().Be(report.Id);
        film.ModelType.Should().Be(ModelType.Film);
        film.Name.Should().Be(report.Title);
        film.Release.Should().Be(report.Release);
        film.YouTubeId.Should().Be(report.YouTubeId);
        film.Services.Should().BeEquivalentTo(report.Services);
        film.PublisherName.Should().Be(organisation.PublisherName);
        film.TwitterHandle.Should().Be(organisation.TwitterHandle);
        film.HashTag.Should().Be(organisation.HashTag);
    }
}
