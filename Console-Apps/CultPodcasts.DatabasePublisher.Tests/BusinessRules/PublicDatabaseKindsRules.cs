using System.Globalization;
using CultPodcasts.DatabasePublisher.Consistency;
using System.Text.Json.Nodes;
using FluentAssertions;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Cosmos;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.Services;
using RedditPodcastPoster.Models.Podcasts;

namespace CultPodcasts.DatabasePublisher.Tests.BusinessRules;

[Collection(PublisherCollection.Name)]
public sealed class PublicDatabaseKindsRules : IDisposable
{
    private readonly DomainTestFixture _fixture = new();
    private readonly PublisherScenario _scenario = new();

    public void Dispose() => _scenario.Dispose();

    [Fact(DisplayName =
        "Public database: when a podcast with platform ids and three episodes (ids, subjects, urls on every " +
        "service, a blank description) is published, then the whole file is exactly the existing podcast text, " +
        "because consumers track these files in git and publishing other kinds must not change a single podcast byte.")]
    public async Task podcast_file_keeps_the_existing_text_byte_for_byte()
    {
        // Arrange
        var podcast = _scenario.GivenPodcast(p =>
        {
            p.AppleId = _fixture.Create<int>();
            p.SpotifyId = _fixture.Create<string>();
            p.YouTubeChannelId = _fixture.Create<string>();
            p.YouTubePlaylistId = _fixture.Create<string>();
        });
        var allServices = _scenario.GivenEpisode(podcast, releasedDaysAgo: 1, e =>
        {
            e.Ids = new EpisodeIds
            {
                Spotify = _fixture.Create<string>(),
                Apple = _fixture.Create<int>(),
                YouTube = _fixture.Create<string>()
            };
            EpisodeServicePresence.Upsert(e, ServiceKeys.Spotify, _fixture.Create<Uri>(), null);
            EpisodeServicePresence.Upsert(e, ServiceKeys.Apple, _fixture.Create<Uri>(), null);
            EpisodeServicePresence.Upsert(e, ServiceKeys.YouTube, _fixture.Create<Uri>(), null);
        });
        var bbcWithSubjects = _scenario.GivenEpisode(podcast, releasedDaysAgo: 3, e =>
        {
            e.Description = " ";
            e.Subjects = [_fixture.Create<string>(), _fixture.Create<string>()];
            EpisodeServicePresence.Upsert(
                e, StreamingServiceWire.ToKey(StreamingService.BbcSounds), _fixture.Create<Uri>(), null);
        });
        var archiveExplicit = _scenario.GivenEpisode(podcast, releasedDaysAgo: 9, e =>
        {
            e.Explicit = true;
            EpisodeServicePresence.Upsert(
                e, StreamingServiceWire.ToKey(StreamingService.InternetArchive), _fixture.Create<Uri>(), null);
        });
        var expected = $$"""
                         {
                           "id": "{{podcast.Id}}",
                           "name": "{{podcast.Name}}",
                           "spotifyId": "{{podcast.SpotifyId}}",
                           "appleId": {{podcast.AppleId}},
                           "youTubeChannelId": "{{podcast.YouTubeChannelId}}",
                           "youTubePlaylistId": "{{podcast.YouTubePlaylistId}}",
                           "episodes": [
                             {
                               "id": "{{allServices.Id}}",
                               "title": "{{allServices.Title}}",
                               "description": "{{allServices.Description}}",
                               "release": "{{Release(allServices)}}",
                               "duration": "{{allServices.Length}}",
                               "explicit": false,
                               "spotifyId": "{{allServices.Ids!.Spotify}}",
                               "appleId": {{allServices.Ids.Apple}},
                               "youTubeId": "{{allServices.Ids.YouTube}}",
                               "urls": {
                                 "spotify": "{{Url(allServices, ServiceKeys.Spotify)}}",
                                 "apple": "{{Url(allServices, ServiceKeys.Apple)}}",
                                 "youtube": "{{Url(allServices, ServiceKeys.YouTube)}}"
                               }
                             },
                             {
                               "id": "{{bbcWithSubjects.Id}}",
                               "title": "{{bbcWithSubjects.Title}}",
                               "release": "{{Release(bbcWithSubjects)}}",
                               "duration": "{{bbcWithSubjects.Length}}",
                               "explicit": false,
                               "subjects": [
                                 "{{bbcWithSubjects.Subjects[0]}}",
                                 "{{bbcWithSubjects.Subjects[1]}}"
                               ],
                               "urls": {
                                 "bbc": "{{Url(bbcWithSubjects, StreamingServiceWire.ToKey(StreamingService.BbcSounds))}}"
                               }
                             },
                             {
                               "id": "{{archiveExplicit.Id}}",
                               "title": "{{archiveExplicit.Title}}",
                               "description": "{{archiveExplicit.Description}}",
                               "release": "{{Release(archiveExplicit)}}",
                               "duration": "{{archiveExplicit.Length}}",
                               "explicit": true,
                               "urls": {
                                 "internetArchive": "{{Url(archiveExplicit, StreamingServiceWire.ToKey(StreamingService.InternetArchive))}}"
                               }
                             }
                           ]
                         }
                         """;

        // Act
        await _scenario.PublishFirstTime();

        // Assert
        _scenario.Files.Keys.Should().BeEquivalentTo(podcast.FileKey);
        Normalise(_scenario.Files[podcast.FileKey]).Should().Be(Normalise(expected));
    }
    [Fact(DisplayName =
        "Public database: when a TV show has live and removed episodes, then it is published as tvshow-{slug}.json " +
        "with the show's name and external ids and only the live episodes, newest first, with their service urls " +
        "sorted by key, because the show is the file and removed episodes must not reach the public repo.")]
    public async Task tv_show_is_published_with_its_live_episodes_newest_first()
    {
        // Arrange
        var show = _scenario.GivenTvShow(s =>
        {
            s.ImdbId = _fixture.Create<string>();
            s.TvdbId = _fixture.Create<int>();
            s.TmdbId = _fixture.Create<int>();
        });
        var oldest = _scenario.GivenTvShowEpisode(show, releasedDaysAgo: 30);
        var newest = _scenario.GivenTvShowEpisode(show, releasedDaysAgo: 2, e =>
        {
            e.Services = new Dictionary<string, ServiceLink>
            {
                [ServiceKeys.YouTube] = new() { Url = _fixture.Create<Uri>() },
                [ServiceKeys.Apple] = new() { Url = _fixture.Create<Uri>() },
                [ServiceKeys.Spotify] = new() { Image = _fixture.Create<Uri>() }
            };
        });
        var middle = _scenario.GivenTvShowEpisode(show, releasedDaysAgo: 10);
        _scenario.GivenTvShowEpisode(show, releasedDaysAgo: 5, e => e.Removed = true);

        // Act
        await _scenario.PublishFirstTime();

        // Assert
        var file = ReadFile(show.FileKey);
        show.FileKey.Should().StartWith(FileKeyFactory.TvShowPrefix);
        PropertyNames(file).Should().Equal("id", "name", "imdbId", "tvdbId", "tmdbId", "episodes");
        file["id"]!.GetValue<Guid>().Should().Be(show.Id);
        file["name"]!.GetValue<string>().Should().Be(show.Name);
        file["imdbId"]!.GetValue<string>().Should().Be(show.ImdbId);
        file["tvdbId"]!.GetValue<long>().Should().Be(show.TvdbId!.Value);
        file["tmdbId"]!.GetValue<int>().Should().Be(show.TmdbId!.Value);
        var episodes = file["episodes"]!.AsArray();
        episodes.Select(e => e!["id"]!.GetValue<Guid>()).Should().Equal(newest.Id, middle.Id, oldest.Id);
        PropertyNames(episodes[0]!.AsObject()).Should()
            .Equal("id", "title", "description", "release", "duration", "explicit", "urls");
        episodes[0]!["title"]!.GetValue<string>().Should().Be(newest.Title);
        PropertyNames(episodes[0]!["urls"]!.AsObject()).Should().Equal(ServiceKeys.Apple, ServiceKeys.YouTube);
    }

    [Fact(DisplayName =
        "Public database: when a news organisation has live and removed reports, then it is published as " +
        "news-{slug}.json with the organisation's name and only the live reports, newest first, because news " +
        "organisations are the container the way podcasts are.")]
    public async Task news_organisation_is_published_with_its_live_reports_newest_first()
    {
        // Arrange
        var organisation = _scenario.GivenNewsOrganisation();
        var older = _scenario.GivenNewsReport(organisation, releasedDaysAgo: 9);
        var newer = _scenario.GivenNewsReport(organisation, releasedDaysAgo: 1);
        _scenario.GivenNewsReport(organisation, releasedDaysAgo: 4, r => r.Removed = true);

        // Act
        await _scenario.PublishFirstTime();

        // Assert
        var file = ReadFile(organisation.FileKey);
        organisation.FileKey.Should().StartWith(FileKeyFactory.NewsOrganisationPrefix);
        PropertyNames(file).Should().Equal("id", "name", "reports");
        file["id"]!.GetValue<Guid>().Should().Be(organisation.Id);
        file["name"]!.GetValue<string>().Should().Be(organisation.Name);
        file["reports"]!.AsArray().Select(r => r!["id"]!.GetValue<Guid>()).Should().Equal(newer.Id, older.Id);
    }

    [Fact(DisplayName =
        "Public database: when a news show has live and removed reports, then it is published as " +
        "newsshow-{slug}.json with the show's name, its owning organisation id and name, and only the live reports " +
        "that carry the show id, newest first, because the show hub renders from one file and desk reports stay " +
        "on the organisation file only (#1616 slice 4).")]
    public async Task news_show_is_published_with_its_live_reports_newest_first()
    {
        // Arrange
        var organisation = _scenario.GivenNewsOrganisation();
        var show = _scenario.GivenNewsShow(organisation);
        var older = _scenario.GivenNewsReport(organisation, releasedDaysAgo: 9, r => r.SetNewsShowProperties(show));
        var newer = _scenario.GivenNewsReport(organisation, releasedDaysAgo: 1, r => r.SetNewsShowProperties(show));
        _scenario.GivenNewsReport(organisation, releasedDaysAgo: 4, r =>
        {
            r.SetNewsShowProperties(show);
            r.Removed = true;
        });
        _scenario.GivenNewsReport(organisation, releasedDaysAgo: 2);

        // Act
        await _scenario.PublishFirstTime();

        // Assert
        var file = ReadFile(show.FileKey);
        show.FileKey.Should().StartWith(FileKeyFactory.NewsShowPrefix);
        PropertyNames(file).Should().Equal("id", "name", "newsOrganisationId", "newsOrganisationName", "reports");
        file["id"]!.GetValue<Guid>().Should().Be(show.Id);
        file["name"]!.GetValue<string>().Should().Be(show.Name);
        file["newsOrganisationId"]!.GetValue<Guid>().Should().Be(organisation.Id);
        file["newsOrganisationName"]!.GetValue<string>().Should().Be(organisation.Name);
        file["reports"]!.AsArray().Select(r => r!["id"]!.GetValue<Guid>()).Should().Equal(newer.Id, older.Id);
    }

    [Fact(DisplayName =
        "Public database: when a news show's denormalised organisation name is stale (the organisation was renamed), " +
        "then the show file carries the live organisation's name, because the outlet name on the show page must " +
        "follow the organisation rename and not wait for the show document to be patched (#1650).")]
    public async Task news_show_file_carries_the_live_organisation_name()
    {
        // Arrange
        var organisation = _scenario.GivenNewsOrganisation();
        var show = _scenario.GivenNewsShow(organisation);
        show.NewsOrganisationName = _fixture.CreateTitleNotContainedIn(organisation.Name);
        _scenario.GivenNewsReport(organisation, releasedDaysAgo: 1, r => r.SetNewsShowProperties(show));

        // Act
        await _scenario.PublishFirstTime();

        // Assert
        ReadFile(show.FileKey)["newsOrganisationName"]!.GetValue<string>().Should().Be(organisation.Name);
    }

    [Fact(DisplayName =
        "Public database: when a news organisation has show reports and a desk report, then its organisation file " +
        "still lists every live report (show reports and the desk report, newest first) alongside the show file, " +
        "because the organisation file is the hub for shows plus desk and must not be deduped against show files " +
        "(#1616 slice 4).")]
    public async Task news_organisation_file_still_holds_show_reports_alongside_the_desk_report()
    {
        // Arrange
        var organisation = _scenario.GivenNewsOrganisation();
        var show = _scenario.GivenNewsShow(organisation);
        var showOlder = _scenario.GivenNewsReport(organisation, releasedDaysAgo: 9, r => r.SetNewsShowProperties(show));
        var showNewer = _scenario.GivenNewsReport(organisation, releasedDaysAgo: 1, r => r.SetNewsShowProperties(show));
        var desk = _scenario.GivenNewsReport(organisation, releasedDaysAgo: 2);

        // Act
        await _scenario.PublishFirstTime();

        // Assert
        var organisationReportIds = ReadFile(organisation.FileKey)["reports"]!.AsArray()
            .Select(r => r!["id"]!.GetValue<Guid>());
        organisationReportIds.Should().Equal(showNewer.Id, desk.Id, showOlder.Id);
        var showReportIds = ReadFile(show.FileKey)["reports"]!.AsArray().Select(r => r!["id"]!.GetValue<Guid>());
        showReportIds.Should().Equal(showNewer.Id, showOlder.Id);
    }

    [Fact(DisplayName =
        "Public database: when a news show's file key does not start with the newsshow- prefix, then the run fails " +
        "naming the required prefix and writes nothing, because the prefix is how the flat folder tells a show file " +
        "from an organisation file.")]
    public async Task news_show_file_key_must_carry_the_newsshow_prefix()
    {
        // Arrange
        var organisation = _scenario.GivenNewsOrganisation();
        var show = _scenario.GivenNewsShow(organisation, s => s.FileKey = FileKeyFactory.GetFileKey(s.Name));
        _scenario.GivenNewsReport(organisation, releasedDaysAgo: 1, r => r.SetNewsShowProperties(show));

        // Act
        var run = () => _scenario.PublishFirstTime();

        // Assert
        (await run.Should().ThrowAsync<PublicDatabaseConsistencyException>())
            .WithMessage($"*{show.FileKey}*must start with the reserved prefix '{FileKeyFactory.NewsShowPrefix}'*");
        _scenario.Files.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "Public database: when a podcast's file key uses the newsshow- prefix, then the run fails saying the prefix " +
        "is reserved for other kinds (the message lists newsshow-), because podcasts must not collide with the " +
        "show namespace.")]
    public async Task podcast_file_key_must_not_use_the_newsshow_prefix()
    {
        // Arrange
        var podcast = _scenario.GivenPodcast(p => p.FileKey = FileKeyFactory.NewsShowPrefix + FileKeyFactory.GetFileKey(p.Name));
        _scenario.GivenEpisode(podcast, releasedDaysAgo: 1);

        // Act
        var run = () => _scenario.PublishFirstTime();

        // Assert
        (await run.Should().ThrowAsync<PublicDatabaseConsistencyException>())
            .WithMessage($"*{podcast.FileKey}*prefix reserved for other kinds*'{FileKeyFactory.NewsShowPrefix}'*");
        _scenario.Files.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "Public database: when two news shows share a file key, then the run fails " +
        "naming the key and both shows and writes nothing, because the second newsshow- file would overwrite the " +
        "first.")]
    public async Task news_show_file_key_collisions_fail_before_anything_is_written()
    {
        // Arrange
        var organisation = _scenario.GivenNewsOrganisation();
        var first = _scenario.GivenNewsShow(organisation);
        var second = _scenario.GivenNewsShow(organisation, s => s.FileKey = first.FileKey);
        _scenario.GivenNewsReport(organisation, releasedDaysAgo: 1, r => r.SetNewsShowProperties(first));
        _scenario.GivenNewsReport(organisation, releasedDaysAgo: 2, r => r.SetNewsShowProperties(second));

        // Act
        var run = () => _scenario.PublishFirstTime();

        // Assert
        var message = (await run.Should().ThrowAsync<PublicDatabaseConsistencyException>()).Which.Message;
        message.Should().Contain("used by more than one item")
            .And.Contain($"'{first.Name}' (id {first.Id})")
            .And.Contain($"'{second.Name}' (id {second.Id})");
        _scenario.Files.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "Public kind: a newsshow- key is a news show (not a news organisation), its required prefix is newsshow-, " +
        "and it counts as reserved, because news- and newsshow- must stay distinguishable in one flat folder.")]
    public void newsshow_prefix_maps_to_the_news_show_kind()
    {
        // Arrange
        var showKey = FileKeyFactory.NewsShowPrefix + FileKeyFactory.GetFileKey(_fixture.CreateTitle());
        var organisationKey = FileKeyFactory.NewsOrganisationPrefix + FileKeyFactory.GetFileKey(_fixture.CreateTitle());

        // Act
        var showKind = PublicKindExtensions.FromFileKey(showKey);
        var organisationKind = PublicKindExtensions.FromFileKey(organisationKey);

        // Assert
        showKind.Should().Be(PublicKind.NewsShow);
        organisationKind.Should().Be(PublicKind.NewsOrganisation);
        PublicKind.NewsShow.RequiredPrefix().Should().Be(FileKeyFactory.NewsShowPrefix);
        PublicKindExtensions.UsesReservedPrefix(showKey).Should().BeTrue();
    }

    [Fact(DisplayName =
        "Public database: when a film is live, then it is published as film-{slug}.json holding the film itself " +
        "(no episodes), because a film has no parent and its file key is the reserved film- prefix plus its title.")]
    public async Task film_is_published_as_a_standalone_file()
    {
        // Arrange
        var film = _scenario.GivenFilm(releasedDaysAgo: 12, f =>
        {
            f.ImdbId = _fixture.Create<string>();
            f.TmdbId = _fixture.Create<int>();
        });

        // Act
        await _scenario.PublishFirstTime();

        // Assert
        var file = ReadFile(film.FileKey);
        film.FileKey.Should().StartWith(FileKeyFactory.FilmPrefix);
        PropertyNames(file).Should().Equal(
            "id", "name", "description", "release", "duration", "explicit", "imdbId", "tmdbId", "urls");
        file["id"]!.GetValue<Guid>().Should().Be(film.Id);
        file["name"]!.GetValue<string>().Should().Be(film.Name);
        file["imdbId"]!.GetValue<string>().Should().Be(film.ImdbId);
        file["tmdbId"]!.GetValue<int>().Should().Be(film.TmdbId!.Value);
    }

    [Fact(DisplayName =
        "Public database: when a TV show, news organisation or film is removed, or a show or organisation has no " +
        "episodes or reports, then no file is written for it, because only live items with content are published " +
        "- the same rule podcasts follow.")]
    public async Task removed_and_empty_items_are_not_published()
    {
        // Arrange
        var liveShow = _scenario.GivenTvShow();
        _scenario.GivenTvShowEpisode(liveShow, releasedDaysAgo: 1);
        var removedShow = _scenario.GivenTvShow(s => s.Removed = true);
        _scenario.GivenTvShowEpisode(removedShow, releasedDaysAgo: 1);
        _scenario.GivenTvShow();
        var liveOrganisation = _scenario.GivenNewsOrganisation();
        _scenario.GivenNewsReport(liveOrganisation, releasedDaysAgo: 1);
        var removedOrganisation = _scenario.GivenNewsOrganisation(o => o.Removed = true);
        _scenario.GivenNewsReport(removedOrganisation, releasedDaysAgo: 1);
        _scenario.GivenNewsOrganisation();
        var liveFilm = _scenario.GivenFilm();
        _scenario.GivenFilm(customize: f => f.Removed = true);

        // Act
        await _scenario.PublishFirstTime();

        // Assert
        _scenario.Files.Keys.Should().BeEquivalentTo(liveShow.FileKey, liveOrganisation.FileKey, liveFilm.FileKey);
    }

    [Fact(DisplayName =
        "Public database: when two films share a file key, then the run fails naming the key and both films and says " +
        "to set a different stored file key in Cosmos (publisher never renames — ADR 0006 / #1041), and writes no " +
        "file at all, because a silent overwrite would swap one item's history for another's.")]
    public async Task duplicate_file_keys_fail_before_anything_is_written()
    {
        // Arrange
        var podcast = _scenario.GivenPodcast();
        _scenario.GivenEpisode(podcast, releasedDaysAgo: 1);
        var title = _fixture.CreateTitle();
        var first = _scenario.GivenFilm(customize: f => f.FileKey = FileKeyFactory.GetFilmFileKey(title));
        var second = _scenario.GivenFilm(customize: f => f.FileKey = FileKeyFactory.GetFilmFileKey(title));

        // Act
        var run = () => _scenario.PublishFirstTime();

        // Assert
        var message = (await run.Should().ThrowAsync<PublicDatabaseConsistencyException>()).Which.Message;
        message.Should().Contain(first.FileKey)
            .And.Contain($"'{first.Name}' (id {first.Id})")
            .And.Contain($"'{second.Name}' (id {second.Id})")
            .And.Contain("different stored file key")
            .And.Contain("never renames");
        _scenario.Files.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "Public database: when two file keys differ only by case, then the run fails, because the files would be " +
        "the same file on a case-insensitive checkout.")]
    public async Task file_keys_differing_only_by_case_fail()
    {
        // Arrange
        var title = _fixture.CreateTitle();
        _scenario.GivenFilm(customize: f => f.FileKey = FileKeyFactory.GetFilmFileKey(title));
        _scenario.GivenFilm(customize: f => f.FileKey = FileKeyFactory.GetFilmFileKey(title).ToUpperInvariant());

        // Act
        var run = () => _scenario.PublishFirstTime();

        // Assert
        await run.Should().ThrowAsync<PublicDatabaseConsistencyException>();
        _scenario.Files.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "Public database: when a TV show has an empty file key, then the run fails naming its id and writes " +
        "nothing, because a file cannot be created without a key.")]
    public async Task empty_file_key_fails_naming_the_item()
    {
        // Arrange
        var show = _scenario.GivenTvShow(s => s.FileKey = " ");
        _scenario.GivenTvShowEpisode(show, releasedDaysAgo: 1);

        // Act
        var run = () => _scenario.PublishFirstTime();

        // Assert
        (await run.Should().ThrowAsync<PublicDatabaseConsistencyException>()).WithMessage($"*{show.Id}*");
        _scenario.Files.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "Public database: when an item's file key does not carry its kind's reserved prefix (a film without " +
        "film-, or a podcast with one), then the run fails, because the prefix is how consumers and the " +
        "publisher keep the kinds apart in one flat folder.")]
    public async Task file_keys_must_carry_their_kinds_prefix()
    {
        // Arrange
        _scenario.GivenFilm(customize: f => f.FileKey = FileKeyFactory.GetFileKey(f.Name));
        _scenario.GivenPodcast(p => p.FileKey = FileKeyFactory.TvShowPrefix + FileKeyFactory.GetFileKey(p.Name));

        // Act
        var run = () => _scenario.PublishFirstTime();

        // Assert
        (await run.Should().ThrowAsync<PublicDatabaseConsistencyException>()).WithMessage("*prefix*");
        _scenario.Files.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "Public database: when a podcast and a TV show are both live with the same id (a half-finished transfer), " +
        "then the run fails naming both and writes nothing, because a file that moved is recognised by its id and " +
        "two live owners of one id would make that guess.")]
    public async Task one_id_on_two_live_items_fails_before_anything_is_written()
    {
        // Arrange
        var podcast = _scenario.GivenPodcast();
        _scenario.GivenEpisode(podcast, releasedDaysAgo: 1);
        var show = _scenario.GivenTvShowFrom(podcast);
        _scenario.GivenTvShowEpisode(show, releasedDaysAgo: 1);

        // Act
        var run = () => _scenario.PublishFirstTime();

        // Assert
        var message = (await run.Should().ThrowAsync<PublicDatabaseConsistencyException>()).Which.Message;
        message.Should().Contain($"Id '{podcast.Id}' belongs to more than one live item")
            .And.Contain("Podcast").And.Contain("TvShow");
        _scenario.Files.Should().BeEmpty();
    }
    [Fact(DisplayName =
        "Public database: when a news organisation is removed, then none of its shows is published even though " +
        "the shows themselves are not flagged removed, because removing an organisation cascades parentRemoved " +
        "onto its reports and leaves the show documents alone (#1616 slice 4).")]
    public async Task removed_organisation_does_not_publish_its_shows()
    {
        // Arrange
        var liveOrganisation = _scenario.GivenNewsOrganisation();
        var liveShow = _scenario.GivenNewsShow(liveOrganisation);
        _scenario.GivenNewsReport(liveOrganisation, releasedDaysAgo: 1, r => r.SetNewsShowProperties(liveShow));
        var removedOrganisation = _scenario.GivenNewsOrganisation(o => o.Removed = true);
        var removedOrganisationShow = _scenario.GivenNewsShow(removedOrganisation);
        _scenario.GivenNewsReport(removedOrganisation, releasedDaysAgo: 1, r =>
            r.SetNewsShowProperties(removedOrganisationShow, organisationRemoved: true));

        // Act
        await _scenario.PublishFirstTime();

        // Assert
        removedOrganisationShow.Removed.Should().NotBe(true);
        _scenario.Files.Keys.Should().BeEquivalentTo(liveOrganisation.FileKey, liveShow.FileKey);
    }

    [Fact(DisplayName =
        "Public database: when a news organisation that was published with a show is now removed, then the " +
        "organisation file and the show file are both deleted as removals and the run succeeds, because a show " +
        "file must not outlive its organisation's file (#1616 slice 4).")]
    public async Task removing_an_organisation_deletes_its_published_show_file()
    {
        // Arrange
        var organisation = _scenario.GivenNewsOrganisation(o => o.Removed = true);
        var show = _scenario.GivenNewsShow(organisation);
        _scenario.GivenNewsReport(organisation, releasedDaysAgo: 1, r =>
            r.SetNewsShowProperties(show, organisationRemoved: true));
        _scenario.GivenExistingFile(organisation.FileKey, organisation.Id);
        _scenario.GivenExistingFile(show.FileKey, show.Id);

        // Act
        var report = await _scenario.Publish();

        // Assert
        report.Applied.Should().BeTrue();
        report.Plan.Deletions.Select(d => d.FileKey).Should().BeEquivalentTo(organisation.FileKey, show.FileKey);
        report.Plan.Deletions.Should().OnlyContain(d => d.Reason == RemovalReason.Removed);
        _scenario.Files.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "Public database: when a show's report is flagged parentRemoved, then the show file leaves it out while a " +
        "report with no parentRemoved flag stays, because parentRemoved hides a report without setting removed on it.")]
    public async Task show_file_leaves_out_parent_removed_reports()
    {
        // Arrange
        var organisation = _scenario.GivenNewsOrganisation();
        var show = _scenario.GivenNewsShow(organisation);
        var kept = _scenario.GivenNewsReport(organisation, releasedDaysAgo: 1, r => r.SetNewsShowProperties(show));
        _scenario.GivenNewsReport(organisation, releasedDaysAgo: 2, r =>
        {
            r.SetNewsShowProperties(show);
            r.ParentRemoved = true;
        });

        // Act
        await _scenario.PublishFirstTime();

        // Assert
        ReadFile(show.FileKey)["reports"]!.AsArray().Select(r => r!["id"]!.GetValue<Guid>())
            .Should().Equal(kept.Id);
    }

    [Fact(DisplayName =
        "Public database: when a live news show has no reports, then no file is published for it while a sibling " +
        "show with a report is, because a show is a candidate only when its partition-scoped report count is above " +
        "zero (#1649).")]
    public async Task news_show_without_reports_is_not_published()
    {
        // Arrange
        var organisation = _scenario.GivenNewsOrganisation();
        var withReport = _scenario.GivenNewsShow(organisation);
        var withoutReport = _scenario.GivenNewsShow(organisation);
        _scenario.GivenNewsReport(organisation, releasedDaysAgo: 1, r => r.SetNewsShowProperties(withReport));
        _scenario.GivenNewsReport(organisation, releasedDaysAgo: 2);

        // Act
        await _scenario.PublishFirstTime();

        // Assert
        _scenario.Files.Keys.Should().BeEquivalentTo(organisation.FileKey, withReport.FileKey);
        _scenario.Files.Keys.Should().NotContain(withoutReport.FileKey);
    }

    [Fact(DisplayName =
        "Public database: when a live news show's only reports are removed, then its file is still published with " +
        "no reports, because the candidate rule counts removed rows as podcasts and organisations do and only the " +
        "file content leaves removed reports out (#1649).")]
    public async Task news_show_with_only_removed_reports_is_still_published()
    {
        // Arrange
        var organisation = _scenario.GivenNewsOrganisation();
        var show = _scenario.GivenNewsShow(organisation);
        _scenario.GivenNewsReport(organisation, releasedDaysAgo: 1, r =>
        {
            r.SetNewsShowProperties(show);
            r.Removed = true;
        });
        _scenario.GivenNewsReport(organisation, releasedDaysAgo: 2);

        // Act
        await _scenario.PublishFirstTime();

        // Assert
        _scenario.Files.Keys.Should().Contain(show.FileKey);
        ReadFile(show.FileKey)["reports"]!.AsArray().Should().BeEmpty();
    }

    [Fact(DisplayName =
        "Public database: when live news shows are checked for candidacy, then each is counted once by its own " +
        "organisation and show id and a removed show is not counted, because the count is the only candidate query " +
        "for a show and replaces enumerating its report documents (#1649).")]
    public async Task news_show_candidacy_counts_each_live_show_once_by_organisation_and_show()
    {
        // Arrange
        var organisation = _scenario.GivenNewsOrganisation();
        var first = _scenario.GivenNewsShow(organisation);
        var second = _scenario.GivenNewsShow(organisation);
        var removed = _scenario.GivenNewsShow(organisation, s => s.Removed = true);
        _scenario.GivenNewsReport(organisation, releasedDaysAgo: 1, r => r.SetNewsShowProperties(first));
        _scenario.GivenNewsReport(organisation, releasedDaysAgo: 2, r => r.SetNewsShowProperties(second));

        // Act
        await _scenario.PublishFirstTime();

        // Assert
        _scenario.NewsShowCountCalls.Should().BeEquivalentTo(
            new (Guid OrganisationId, Guid NewsShowId)[]
            {
                (organisation.Id, first.Id),
                (organisation.Id, second.Id)
            });
        _scenario.NewsShowCountCalls.Should().NotContain(c => c.NewsShowId == removed.Id);
    }

    private JsonObject ReadFile(string fileKey) => JsonNode.Parse(_scenario.Files[fileKey])!.AsObject();

    private static IEnumerable<string> PropertyNames(JsonObject node) => node.Select(p => p.Key);

    private static string Normalise(string text) => text.Replace("\r\n", "\n");

    private static string Release(Episode episode) =>
        episode.ReleaseUtc.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    private static string Url(Episode episode, string key) =>
        EpisodeServicePresence.TryGetUrl(episode, key)!.OriginalString;
}
