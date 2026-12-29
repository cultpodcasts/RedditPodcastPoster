using System.Linq.Expressions;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Moq.AutoMock;
using Api.Models;
using Api.Services.Episodes;
using Api.Services.Films;
using Api.Services.TvShows;
using RedditPodcastPoster.Cloudflare.Models;
using RedditPodcastPoster.EntitySearchIndexer.D1Search;
using RedditPodcastPoster.EntitySearchIndexer.Services;
using RedditPodcastPoster.Episodes.TestSupport.Fakes;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.Films;
using RedditPodcastPoster.Models.News;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.Models.Services;
using RedditPodcastPoster.Models.TvShows;
using RedditPodcastPoster.Models.YouTube;
using RedditPodcastPoster.Persistence.Abstractions.Providers;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.Persistence.Providers;
using RedditPodcastPoster.PodcastServices.Updaters;
using RedditPodcastPoster.Search.Models;
using RedditPodcastPoster.UrlShortening.Services;
using RedditPodcastPoster.UrlSubmission.Models;
using RedditPodcastPoster.UrlSubmission.Services;
using Xunit;

namespace FunctionHost.Tests.BusinessRules.EpisodeAttachRestore;

public class EpisodeAttachRestoreServiceRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private readonly InMemoryPodcastRepository _podcasts = new();
    private readonly InMemoryEpisodeRepository _episodes = new();
    private readonly IJsonSerializerOptionsProvider _jsonOptions = new JsonSerializerOptionsProvider();
    private readonly List<IReadOnlyList<EpisodeSearchRecord>> _uploads = [];
    private readonly List<D1SearchDocument> _d1Upserts = [];
    private readonly List<PodcastEpisode> _shortLinkRestores = [];
    private bool _searchUploadSucceeds = true;
    private NewsReport? _news;
    private int _newsReplaces;
    private int _newsReplaceFailures;
    private TvShowEpisode? _tv;
    private Film? _film;
    private TvShow? _show;
    private Film? _otherFilm;

    public EpisodeAttachRestoreServiceRules()
    {
        _mocker.Use<IPodcastRepository>(_podcasts);
        _mocker.Use<IEpisodeRepository>(_episodes);
        _mocker.Use(_jsonOptions);
        _mocker.Use(NullLogger<EpisodeAttachRestoreService>.Instance);
        _mocker.GetMock<IPlayableSearchDocumentSwap>()
            .Setup(s => s.UploadAsync(It.IsAny<IReadOnlyList<EpisodeSearchRecord>>(), It.IsAny<CancellationToken>()))
            .Callback<IReadOnlyList<EpisodeSearchRecord>, CancellationToken>((docs, _) => _uploads.Add(docs.ToList()))
            .ReturnsAsync(() => _searchUploadSucceeds);
        _mocker.GetMock<ID1SearchSyncClient>()
            .Setup(c => c.UpsertDocuments(It.IsAny<IReadOnlyCollection<D1SearchDocument>>(), It.IsAny<CancellationToken>()))
            .Callback<IReadOnlyCollection<D1SearchDocument>, CancellationToken>((docs, _) => _d1Upserts.AddRange(docs))
            .ReturnsAsync(D1SearchSyncResult.Empty);
        _mocker.GetMock<IShortnerService>()
            .Setup(s => s.Restore(It.IsAny<PodcastEpisode>()))
            .Callback<PodcastEpisode>(pe => _shortLinkRestores.Add(pe))
            .ReturnsAsync(new WriteResult(true));

        _mocker.GetMock<INewsReportRepository>()
            .Setup(r => r.GetBy(It.IsAny<Expression<Func<NewsReport, bool>>>()))
            .ReturnsAsync((Expression<Func<NewsReport, bool>> predicate) =>
                _news is not null && predicate.Compile()(_news) ? _news : null);
        _mocker.GetMock<INewsReportRepository>()
            .Setup(r => r.GetNewsReportWithETag(It.IsAny<Guid>(), It.IsAny<Guid>()))
            .ReturnsAsync((Guid organisationId, Guid id) =>
                _news is { } report && report.Id == id && report.NewsOrganisationId == organisationId
                    ? new ETagged<NewsReport>(Clone(report), "1")
                    : null);
        _mocker.GetMock<INewsReportRepository>()
            .Setup(r => r.TryReplace(It.IsAny<NewsReport>(), It.IsAny<string>()))
            .ReturnsAsync((NewsReport report, string _) =>
            {
                _newsReplaces++;
                if (_newsReplaceFailures > 0)
                {
                    _newsReplaceFailures--;
                    return false;
                }

                _news = Clone(report);
                return true;
            });

        _mocker.GetMock<ITvShowEpisodeRepository>()
            .Setup(r => r.GetBy(It.IsAny<Expression<Func<TvShowEpisode, bool>>>()))
            .ReturnsAsync((Expression<Func<TvShowEpisode, bool>> predicate) =>
                _tv is not null && predicate.Compile()(_tv) ? _tv : null);
        _mocker.GetMock<ITvShowEpisodeRepository>()
            .Setup(r => r.GetTvShowEpisodeWithETag(It.IsAny<Guid>(), It.IsAny<Guid>()))
            .ReturnsAsync((Guid showId, Guid id) =>
                _tv is { } tv && tv.Id == id && tv.TvShowId == showId
                    ? new ETagged<TvShowEpisode>(Clone(tv), "1")
                    : null);
        _mocker.GetMock<ITvShowEpisodeRepository>()
            .Setup(r => r.TryReplace(It.IsAny<TvShowEpisode>(), It.IsAny<string>()))
            .ReturnsAsync((TvShowEpisode tv, string _) =>
            {
                _tv = Clone(tv);
                return true;
            });

        _mocker.GetMock<IFilmRepository>()
            .Setup(r => r.GetFilm(It.IsAny<Guid>()))
            .ReturnsAsync((Guid id) => _film is not null && _film.Id == id ? Clone(_film) : null);
        _mocker.GetMock<IFilmRepository>()
            .Setup(r => r.Update(It.IsAny<Guid>(), It.IsAny<Func<Film, bool>>()))
            .ReturnsAsync((Guid id, Func<Film, bool> mutate) =>
            {
                if (_film is null || _film.Id != id)
                {
                    return null;
                }

                var copy = Clone(_film);
                if (mutate(copy))
                {
                    _film = copy;
                }

                return copy;
            });
        _mocker.GetMock<ITvShowRepository>()
            .Setup(r => r.GetTvShowForUpdate(It.IsAny<Guid>()))
            .ReturnsAsync((Guid id) =>
                _show is not null && _show.Id == id ? new TvShowVersion(Clone(_show), "1") : null);
        _mocker.GetMock<ITvShowRepository>()
            .Setup(r => r.Update(It.IsAny<Guid>(), It.IsAny<Func<TvShow, bool>>()))
            .ReturnsAsync((Guid id, Func<TvShow, bool> mutate) =>
            {
                if (_show is null || _show.Id != id)
                {
                    return null;
                }

                var copy = Clone(_show);
                if (mutate(copy))
                {
                    _show = copy;
                }

                return copy;
            });
    }

    private static T Clone<T>(T value) =>
        JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(value))!;

    private sealed record Scenario(Podcast Podcast, Episode Row, JsonElement Dump, Guid TargetId, Guid DecoyAlternateSource);

    /// <summary>
    /// A podcast episode that was attached: the target holds the proof (an alternate stamped with the episode id,
    /// or a trailer whose id is the episode id) next to an unrelated entry, service link and subject; the episode
    /// row is gone unless asked for (only the dump remains).
    /// </summary>
    private Scenario Attached(
        EpisodeAttachKind kind,
        EpisodeAttachTargetKind targetKind,
        bool rowStillExists = false,
        bool withProof = true)
    {
        var podcast = _fixture.CreatePodcast();
        var row = _fixture.CreateStoredEpisodeWithYouTubeOnly(podcast);
        row.Posted = true;
        row.TweetPost = _fixture.CreateTitle();
        row.BlueskyPost = _fixture.CreateTitle();
        _podcasts.Seed(podcast);
        if (rowStillExists)
        {
            _episodes.Seed(row);
        }

        var dump = JsonSerializer.SerializeToElement(row, _jsonOptions.GetJsonSerializerOptions());
        var decoySource = _fixture.CreateGuid();
        var decoy = new YouTubeAlternate
        {
            YouTubeId = _fixture.CreateYouTubeId(),
            Url = new Uri("https://www.youtube.com/watch?v=VCRf_qazO9s"),
            SourceEpisodeId = decoySource,
            AddedAt = DateTime.UtcNow
        };
        var alternates = withProof
            ? new List<YouTubeAlternate>
            {
                decoy,
                YouTubeAlternates.FromEpisode(row, DateTime.UtcNow, podcast.YouTubeChannelId, podcast.Name)!
            }
            : new List<YouTubeAlternate> { decoy };
        var services = new Dictionary<string, ServiceLink>
        {
            [ServiceKeys.YouTube] = new() { Url = new Uri("https://www.youtube.com/watch?v=VCRf_qazO9s") },
            [ServiceKeys.Spotify] = new() { Url = new Uri("https://open.spotify.com/episode/decoy") }
        };
        var subject = _fixture.CreateShortTitle();
        Guid targetId;
        switch (kind, targetKind)
        {
            case (EpisodeAttachKind.YouTubeAlternate, EpisodeAttachTargetKind.NewsReport):
                _news = new NewsReport(_fixture.CreateTitle())
                {
                    Id = _fixture.CreateGuid(),
                    NewsOrganisationId = _fixture.CreateGuid(),
                    NewsOrganisationName = _fixture.CreateTitle(),
                    Services = services,
                    AdditionalYouTube = alternates,
                    Subjects = [subject]
                };
                _news.YouTubeId = "VCRf_qazO9s";
                targetId = _news.Id;
                break;
            case (EpisodeAttachKind.YouTubeAlternate, EpisodeAttachTargetKind.TvShowEpisode):
                _tv = new TvShowEpisode(_fixture.CreateTitle())
                {
                    Id = _fixture.CreateGuid(),
                    TvShowId = _fixture.CreateGuid(),
                    TvShowName = _fixture.CreateTitle(),
                    Services = services,
                    AdditionalYouTube = alternates,
                    Subjects = [subject]
                };
                _tv.YouTubeId = "VCRf_qazO9s";
                targetId = _tv.Id;
                break;
            case (EpisodeAttachKind.YouTubeAlternate, EpisodeAttachTargetKind.Episode):
                var targetPodcast = _fixture.CreatePodcast();
                var target = _fixture.CreateStoredEpisodeWithYouTubeOnly(targetPodcast);
                target.AdditionalYouTube = alternates;
                target.Subjects = [subject];
                _podcasts.Seed(targetPodcast);
                _episodes.Seed(target);
                targetId = target.Id;
                break;
            case (EpisodeAttachKind.YouTubeAlternate, EpisodeAttachTargetKind.Film):
                _film = NewFilm(f =>
                {
                    f.Services = services;
                    f.AdditionalYouTube = alternates;
                    f.Subjects = [subject];
                });
                targetId = _film.Id;
                break;
            case (EpisodeAttachKind.FilmTrailer, _):
                var filmTrailers = new List<FilmTrailer>
                {
                    new()
                    {
                        Id = _fixture.CreateGuid(), Title = _fixture.CreateTitle(),
                        Url = new Uri("https://www.youtube.com/watch?v=VCRf_qazO9s")
                    }
                };
                if (withProof)
                {
                    filmTrailers.Add(FilmTrailerFactory.From(row, null)!);
                }

                _film = NewFilm(f => f.Trailers = filmTrailers);
                _otherFilm = NewFilm(f => f.Trailers =
                [
                    new FilmTrailer
                    {
                        Id = _fixture.CreateGuid(), Title = _fixture.CreateTitle(),
                        Url = new Uri("https://www.youtube.com/watch?v=abcdefghijk")
                    }
                ]);
                targetId = _film.Id;
                break;
            default:
                var showTrailers = new List<TvShowTrailer>
                {
                    new()
                    {
                        Id = _fixture.CreateGuid(), Title = _fixture.CreateTitle(),
                        Url = new Uri("https://www.youtube.com/watch?v=VCRf_qazO9s")
                    }
                };
                if (withProof)
                {
                    showTrailers.Add(TvShowTrailerFactory.From(row, null)!);
                }

                _show = new TvShow { Id = _fixture.CreateGuid(), Name = _fixture.CreateTitle(), Trailers = showTrailers };
                targetId = _show.Id;
                break;
        }

        return new Scenario(podcast, row, dump, targetId, decoySource);
    }

    private Film NewFilm(Action<Film> configure)
    {
        var film = new Film { Id = _fixture.CreateGuid(), Name = _fixture.CreateTitle() };
        configure(film);
        return film;
    }

    private Task<EpisodeAttachRestoreResult> Restore(
        Scenario s,
        EpisodeAttachKind kind,
        EpisodeAttachTargetKind targetKind,
        Guid? podcastId = null,
        Guid? episodeId = null,
        Guid? targetId = null,
        JsonElement? dump = null) =>
        _mocker.CreateInstance<EpisodeAttachRestoreService>().RestoreAsync(
            new EpisodeAttachRestoreCommand(
                podcastId ?? s.Podcast.Id,
                episodeId ?? s.Row.Id,
                new EpisodeAttachRestoreRequest(kind, targetKind, targetId ?? s.TargetId, dump ?? s.Dump)),
            CancellationToken.None);

    private void AssertNothingWritten()
    {
        _episodes.SavedEpisodes.Should().BeEmpty();
        _episodes.Replaces.Should().BeEmpty();
        _uploads.Should().BeEmpty();
        _d1Upserts.Should().BeEmpty();
        _shortLinkRestores.Should().BeEmpty();
        _newsReplaces.Should().Be(0);
        _mocker.GetMock<IFilmRepository>().Verify(
            r => r.Update(It.IsAny<Guid>(), It.IsAny<Func<Film, bool>>()), Times.Never);
        _mocker.GetMock<ITvShowRepository>().Verify(
            r => r.Update(It.IsAny<Guid>(), It.IsAny<Func<TvShow, bool>>()), Times.Never);
    }

    private IReadOnlyList<YouTubeAlternate>? AlternatesOn(EpisodeAttachTargetKind kind, Guid id) => kind switch
    {
        EpisodeAttachTargetKind.NewsReport => _news!.AdditionalYouTube,
        EpisodeAttachTargetKind.TvShowEpisode => _tv!.AdditionalYouTube,
        EpisodeAttachTargetKind.Film => _film!.AdditionalYouTube,
        _ => _episodes.GetStored(id).AdditionalYouTube
    };

    [Theory(DisplayName =
        "Undoing a YouTube-alternate attach saves the episode row from the supplied dump and removes only that episode's alternate from a news report, TV episode, film or podcast episode (RPP #1876).")]
    [InlineData(EpisodeAttachTargetKind.NewsReport)]
    [InlineData(EpisodeAttachTargetKind.TvShowEpisode)]
    [InlineData(EpisodeAttachTargetKind.Film)]
    [InlineData(EpisodeAttachTargetKind.Episode)]
    public async Task undoing_an_alternate_attach_restores_the_row_and_removes_only_that_alternate(
        EpisodeAttachTargetKind targetKind)
    {
        // Arrange
        var s = Attached(EpisodeAttachKind.YouTubeAlternate, targetKind);

        // Act
        var result = await Restore(s, EpisodeAttachKind.YouTubeAlternate, targetKind);

        // Assert
        result.Status.Should().Be(EpisodeAttachRestoreStatus.Accepted);
        result.TargetReverted.Should().BeTrue();
        result.EpisodeId.Should().Be(s.Row.Id);
        result.TargetId.Should().Be(s.TargetId);
        _episodes.GetStored(s.Row.Id).Title.Should().Be(s.Row.Title);
        var remaining = AlternatesOn(targetKind, s.TargetId);
        remaining.Should().ContainSingle().Which.SourceEpisodeId.Should().Be(s.DecoyAlternateSource);
    }

    [Fact(DisplayName =
        "Undoing an attach restores the row, not saves it, so the row's audit log comes back with it (#2194).")]
    public async Task undo_restores_the_row_with_its_history()
    {
        // Arrange
        var s = Attached(EpisodeAttachKind.YouTubeAlternate, EpisodeAttachTargetKind.Episode);

        // Act
        await Restore(s, EpisodeAttachKind.YouTubeAlternate, EpisodeAttachTargetKind.Episode);

        // Assert
        _episodes.RestoredIds.Should().Equal(s.Row.Id);
    }

    [Fact(DisplayName =
        "Undoing an attach leaves every other additionalYouTube entry, service link and subject on the target untouched, and reports the merged service links instead of reverting them (RPP #1876).")]
    public async Task undoing_leaves_the_rest_of_the_target_untouched_and_reports_merged_links()
    {
        // Arrange
        var s = Attached(EpisodeAttachKind.YouTubeAlternate, EpisodeAttachTargetKind.NewsReport);
        s.Row.Services![ServiceKeys.Spotify] = new ServiceLink { Url = new Uri("https://open.spotify.com/episode/decoy") };
        var dump = JsonSerializer.SerializeToElement(s.Row, _jsonOptions.GetJsonSerializerOptions());
        var before = Clone(_news!);

        // Act
        var result = await Restore(s, EpisodeAttachKind.YouTubeAlternate, EpisodeAttachTargetKind.NewsReport, dump: dump);

        // Assert
        result.Status.Should().Be(EpisodeAttachRestoreStatus.Accepted);
        _news!.Services.Should().BeEquivalentTo(before.Services);
        _news.Subjects.Should().BeEquivalentTo(before.Subjects);
        _news.AdditionalYouTube.Should().ContainSingle(a => a.SourceEpisodeId == s.DecoyAlternateSource);
        result.UnrevertedTargetLinks.Should().Contain(ServiceKeys.Spotify);
        result.UnrevertedTargetLinks.Should().NotContain(ServiceKeys.YouTube);
    }

    [Fact(DisplayName =
        "Undoing a film-trailer attach removes only the trailer whose id is the episode id, leaves the film's other trailers, and never touches another film (RPP #1876).")]
    public async Task undoing_a_film_trailer_removes_only_that_trailer()
    {
        // Arrange
        var s = Attached(EpisodeAttachKind.FilmTrailer, EpisodeAttachTargetKind.Film);
        var otherBefore = Clone(_otherFilm!);

        // Act
        var result = await Restore(s, EpisodeAttachKind.FilmTrailer, EpisodeAttachTargetKind.Film);

        // Assert
        result.Status.Should().Be(EpisodeAttachRestoreStatus.Accepted);
        _film!.Trailers.Should().ContainSingle().Which.Id.Should().NotBe(s.Row.Id);
        _otherFilm.Should().BeEquivalentTo(otherBefore);
        _mocker.GetMock<IFilmRepository>().Verify(
            r => r.Update(It.Is<Guid>(id => id != s.TargetId), It.IsAny<Func<Film, bool>>()), Times.Never);
        _episodes.GetStored(s.Row.Id).Should().NotBeNull();
        result.UnrevertedTargetLinks.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "Undoing a TV show trailer attach removes only that trailer and never deletes the show, even a show the attach created (RPP #1876).")]
    public async Task undoing_a_tv_show_trailer_never_deletes_the_show()
    {
        // Arrange
        var s = Attached(EpisodeAttachKind.TvShowTrailer, EpisodeAttachTargetKind.TvShow);

        // Act
        var result = await Restore(s, EpisodeAttachKind.TvShowTrailer, EpisodeAttachTargetKind.TvShow);

        // Assert
        result.Status.Should().Be(EpisodeAttachRestoreStatus.Accepted);
        _show!.Trailers.Should().ContainSingle().Which.Id.Should().NotBe(s.Row.Id);
        _mocker.GetMock<ITvShowRepository>().Verify(r => r.Delete(It.IsAny<Guid>()), Times.Never);
        _uploads.Should().ContainSingle().Which.Should().ContainSingle(
            "a TV show has no search document, only the restored episode is uploaded");
    }

    [Fact(DisplayName =
        "A restored episode is uploaded to Azure search and mirrored to D1, and the target's search document is re-uploaded without the alternate (RPP #1876).")]
    public async Task restored_episode_and_target_are_pushed_to_search_and_d1()
    {
        // Arrange
        var s = Attached(EpisodeAttachKind.YouTubeAlternate, EpisodeAttachTargetKind.NewsReport);

        // Act
        await Restore(s, EpisodeAttachKind.YouTubeAlternate, EpisodeAttachTargetKind.NewsReport);

        // Assert
        var docs = _uploads.Should().ContainSingle().Subject;
        docs.Select(d => d.Id).Should().BeEquivalentTo([s.Row.Id.ToString(), s.TargetId.ToString()]);
        _d1Upserts.Select(d => d.Id).Should().BeEquivalentTo([s.Row.Id.ToString(), s.TargetId.ToString()]);
    }

    [Fact(DisplayName =
        "The restored episode's short link is written with the unconditional restore, never the create-if-absent write or a redirect (RPP #1876).")]
    public async Task short_link_is_restored_unconditionally()
    {
        // Arrange
        var s = Attached(EpisodeAttachKind.YouTubeAlternate, EpisodeAttachTargetKind.NewsReport);

        // Act
        await Restore(s, EpisodeAttachKind.YouTubeAlternate, EpisodeAttachTargetKind.NewsReport);

        // Assert
        _shortLinkRestores.Should().ContainSingle().Which.Episode.Id.Should().Be(s.Row.Id);
        _mocker.GetMock<IShortnerService>().Verify(
            x => x.Write(It.IsAny<PodcastEpisode>(), It.IsAny<bool>()), Times.Never);
        _mocker.GetMock<IShortnerService>().Verify(
            x => x.Redirect(It.IsAny<PodcastEpisode>(), It.IsAny<string>()), Times.Never);
    }

    [Fact(DisplayName =
        "The row is saved with Save, not TryReplace, so homepage counters and the podcast's latest release are re-applied; posted state in the dump comes back with it (RPP #1876 / #1898).")]
    public async Task row_is_saved_with_save_and_keeps_posted_state()
    {
        // Arrange
        var s = Attached(EpisodeAttachKind.YouTubeAlternate, EpisodeAttachTargetKind.NewsReport);

        // Act
        await Restore(s, EpisodeAttachKind.YouTubeAlternate, EpisodeAttachTargetKind.NewsReport);

        // Assert
        _episodes.SavedEpisodes.Should().ContainSingle().Which.Posted.Should().BeTrue();
        _episodes.Replaces.Should().BeEmpty();
        _episodes.GetStored(s.Row.Id).ReleaseUtc.Should().Be(s.Row.ReleaseUtc);
        _episodes.GetStored(s.Row.Id).ReleaseUtc.Kind.Should().Be(DateTimeKind.Utc);
    }

    [Fact(DisplayName =
        "A second undo of the same attach is refused with 409 AlreadyRestored and writes nothing: the episode exists and the target holds no proof (RPP #1876).")]
    public async Task second_undo_is_already_restored_and_writes_nothing()
    {
        // Arrange
        var s = Attached(EpisodeAttachKind.YouTubeAlternate, EpisodeAttachTargetKind.NewsReport,
            rowStillExists: true, withProof: false);

        // Act
        var result = await Restore(s, EpisodeAttachKind.YouTubeAlternate, EpisodeAttachTargetKind.NewsReport);

        // Assert
        result.Status.Should().Be(EpisodeAttachRestoreStatus.Conflict);
        result.Reason.Should().Be(EpisodeAttachRestoreReason.AlreadyRestored);
        AssertNothingWritten();
    }

    [Fact(DisplayName =
        "An interrupted undo resumes: with the episode row saved and the target still holding the proof, a re-send removes the proof and completes without saving the row again (RPP #1876).")]
    public async Task interrupted_undo_resumes_without_duplicating_the_row()
    {
        // Arrange
        var s = Attached(EpisodeAttachKind.YouTubeAlternate, EpisodeAttachTargetKind.NewsReport, rowStillExists: true);

        // Act
        var result = await Restore(s, EpisodeAttachKind.YouTubeAlternate, EpisodeAttachTargetKind.NewsReport);

        // Assert
        result.Status.Should().Be(EpisodeAttachRestoreStatus.Accepted);
        _episodes.SavedEpisodes.Should().BeEmpty();
        _news!.AdditionalYouTube.Should().ContainSingle();
        _uploads.Should().ContainSingle();
    }

    [Theory(DisplayName =
        "Undoing is refused with 409 and writes nothing when the episode id is already a TV episode, film or news report: that is a move, not an attach (RPP #1876).")]
    [InlineData("tv")]
    [InlineData("film")]
    [InlineData("news")]
    public async Task same_id_move_is_refused(string kind)
    {
        // Arrange
        var s = Attached(EpisodeAttachKind.YouTubeAlternate, EpisodeAttachTargetKind.Episode);
        switch (kind)
        {
            case "tv":
                _tv = new TvShowEpisode(_fixture.CreateTitle()) { Id = s.Row.Id, TvShowId = _fixture.CreateGuid() };
                break;
            case "film":
                _film = NewFilm(f => f.Id = s.Row.Id);
                break;
            default:
                _news = new NewsReport(_fixture.CreateTitle())
                    { Id = s.Row.Id, NewsOrganisationId = _fixture.CreateGuid() };
                break;
        }

        // Act
        var result = await Restore(s, EpisodeAttachKind.YouTubeAlternate, EpisodeAttachTargetKind.Episode);

        // Assert
        result.Status.Should().Be(EpisodeAttachRestoreStatus.Conflict);
        result.Reason.Should().Be(EpisodeAttachRestoreReason.IdentityInUse);
        AssertNothingWritten();
    }

    [Theory(DisplayName =
        "Undoing is refused with 409 NotAttached and writes nothing when the target holds no alternate or trailer for the episode (RPP #1876).")]
    [InlineData(EpisodeAttachKind.YouTubeAlternate, EpisodeAttachTargetKind.NewsReport)]
    [InlineData(EpisodeAttachKind.FilmTrailer, EpisodeAttachTargetKind.Film)]
    [InlineData(EpisodeAttachKind.TvShowTrailer, EpisodeAttachTargetKind.TvShow)]
    public async Task not_attached_is_refused(EpisodeAttachKind kind, EpisodeAttachTargetKind targetKind)
    {
        // Arrange
        var s = Attached(kind, targetKind, withProof: false);

        // Act
        var result = await Restore(s, kind, targetKind);

        // Assert
        result.Status.Should().Be(EpisodeAttachRestoreStatus.Conflict);
        result.Reason.Should().Be(EpisodeAttachRestoreReason.NotAttached);
        AssertNothingWritten();
    }

    [Theory(DisplayName =
        "Undoing is refused with 409 Mismatch and writes nothing when the dump row's YouTube id or trailer url differs from the target's alternate or trailer (RPP #1876).")]
    [InlineData(EpisodeAttachKind.YouTubeAlternate, EpisodeAttachTargetKind.NewsReport)]
    [InlineData(EpisodeAttachKind.FilmTrailer, EpisodeAttachTargetKind.Film)]
    public async Task mismatched_dump_is_refused(EpisodeAttachKind kind, EpisodeAttachTargetKind targetKind)
    {
        // Arrange
        var s = Attached(kind, targetKind);
        var other = _fixture.CreateStoredEpisodeWithYouTubeOnly(s.Podcast);
        other.Id = s.Row.Id;
        var dump = JsonSerializer.SerializeToElement(other, _jsonOptions.GetJsonSerializerOptions());

        // Act
        var result = await Restore(s, kind, targetKind, dump: dump);

        // Assert
        result.Status.Should().Be(EpisodeAttachRestoreStatus.Conflict);
        result.Reason.Should().Be(EpisodeAttachRestoreReason.Mismatch);
        AssertNothingWritten();
    }

    private void StubHolder(string youTubeId, Guid holderId, Guid mustExclude1, Guid mustExclude2) =>
        _mocker.GetMock<IUrlMembershipLookup>()
            .Setup(lookup => lookup.FindYouTubeHolderExcluding(
                youTubeId,
                It.Is<IReadOnlyCollection<Guid>>(except => except.Contains(mustExclude1) && except.Contains(mustExclude2)),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new CatalogueServiceUrlOwner("Film", null, holderId));

    [Fact(DisplayName =
        "Undoing is refused with 409 naming the holder when a YouTube id of the row is held by another catalogue item, and writes nothing; the holder lookup is asked to exclude the episode and the target (RPP #1876).")]
    public async Task youtube_id_held_by_another_item_is_refused()
    {
        // Arrange
        var s = Attached(EpisodeAttachKind.YouTubeAlternate, EpisodeAttachTargetKind.NewsReport);
        var holderId = _fixture.CreateGuid();
        var youTubeId = EpisodeServicePresence.YouTubeEpisodeId(s.Row)!;
        StubHolder(youTubeId, holderId, s.Row.Id, s.TargetId);

        // Act
        var result = await Restore(s, EpisodeAttachKind.YouTubeAlternate, EpisodeAttachTargetKind.NewsReport);

        // Assert
        result.Status.Should().Be(EpisodeAttachRestoreStatus.Conflict);
        result.Reason.Should().Be(EpisodeAttachRestoreReason.HeldByAnother);
        result.Error.Should().Contain(holderId.ToString());
        AssertNothingWritten();
    }

    [Theory(DisplayName =
        "The holder lookup excludes both the episode id and the target id, on a first run and on a resume where the row already holds its own YouTube id, so neither the restored row nor the target's own entry blocks the undo (RPP #1876).")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task holder_lookup_excludes_the_episode_and_the_target(bool resume)
    {
        // Arrange
        var s = Attached(EpisodeAttachKind.YouTubeAlternate, EpisodeAttachTargetKind.NewsReport, rowStillExists: resume);
        var youTubeId = EpisodeServicePresence.YouTubeEpisodeId(s.Row)!;
        IReadOnlyCollection<Guid>? excluded = null;
        _mocker.GetMock<IUrlMembershipLookup>()
            .Setup(lookup => lookup.FindYouTubeHolderExcluding(
                youTubeId, It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .Callback<string, IReadOnlyCollection<Guid>, CancellationToken>((_, except, _) => excluded = except)
            .ReturnsAsync((CatalogueServiceUrlOwner?)null);

        // Act
        var result = await Restore(s, EpisodeAttachKind.YouTubeAlternate, EpisodeAttachTargetKind.NewsReport);

        // Assert
        result.Status.Should().Be(EpisodeAttachRestoreStatus.Accepted);
        excluded.Should().NotBeNull();
        excluded.Should().Contain([s.Row.Id, s.TargetId]);
        _mocker.GetMock<IUrlMembershipLookup>().Verify(
            lookup => lookup.FindYouTubeHolderExcluding(
                youTubeId, It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Theory(DisplayName =
        "Undoing never removes an alternate that this episode's attach did not add: an alternate with the row's own YouTube id but another source episode (a sibling sharing the video) or no source (curator-added) stays, and the answer is 409 NotAttached with no writes (RPP #1876).")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task an_alternate_with_the_same_youtube_id_but_another_source_is_never_removed(bool otherSource)
    {
        // Arrange
        var s = Attached(EpisodeAttachKind.YouTubeAlternate, EpisodeAttachTargetKind.NewsReport, withProof: false);
        var sameVideo = YouTubeAlternates.FromEpisode(s.Row, DateTime.UtcNow, null, null)!;
        sameVideo.SourceEpisodeId = otherSource ? _fixture.CreateGuid() : null;
        _news!.AdditionalYouTube!.Add(sameVideo);
        var before = _news.AdditionalYouTube.Select(a => (a.YouTubeId, a.SourceEpisodeId)).ToList();

        // Act
        var result = await Restore(s, EpisodeAttachKind.YouTubeAlternate, EpisodeAttachTargetKind.NewsReport);

        // Assert
        result.Status.Should().Be(EpisodeAttachRestoreStatus.Conflict);
        result.Reason.Should().Be(EpisodeAttachRestoreReason.NotAttached);
        _news.AdditionalYouTube!.Select(a => (a.YouTubeId, a.SourceEpisodeId)).Should().Equal(before);
        AssertNothingWritten();
    }

    [Fact(DisplayName =
        "When a sibling's alternate with the same YouTube id sits next to this episode's own stamped alternate, only the stamped one is removed (RPP #1876).")]
    public async Task only_the_stamped_alternate_is_removed_when_a_sibling_shares_the_video()
    {
        // Arrange
        var s = Attached(EpisodeAttachKind.YouTubeAlternate, EpisodeAttachTargetKind.NewsReport);
        var sibling = YouTubeAlternates.FromEpisode(s.Row, DateTime.UtcNow, null, null)!;
        var siblingSource = _fixture.CreateGuid();
        sibling.SourceEpisodeId = siblingSource;
        _news!.AdditionalYouTube!.Insert(0, sibling);

        // Act
        var result = await Restore(s, EpisodeAttachKind.YouTubeAlternate, EpisodeAttachTargetKind.NewsReport);

        // Assert
        result.Status.Should().Be(EpisodeAttachRestoreStatus.Accepted);
        _news.AdditionalYouTube!.Select(a => a.SourceEpisodeId).Should()
            .BeEquivalentTo([siblingSource, s.DecoyAlternateSource]);
    }

    [Fact(DisplayName =
        "On a resume the stored episode row, not the supplied dump row, is what Azure search, D1 and the short link are given, so a later edit to the row is not overwritten with stale data (RPP #1876).")]
    public async Task resume_uses_the_stored_row_for_search_d1_and_short_link()
    {
        // Arrange
        var s = Attached(EpisodeAttachKind.YouTubeAlternate, EpisodeAttachTargetKind.NewsReport, rowStillExists: true);
        var edited = Clone(s.Row);
        edited.Title = _fixture.CreateTitle();
        _episodes.Seed(edited);

        // Act
        var result = await Restore(s, EpisodeAttachKind.YouTubeAlternate, EpisodeAttachTargetKind.NewsReport);

        // Assert
        result.Status.Should().Be(EpisodeAttachRestoreStatus.Accepted);
        _uploads.Should().ContainSingle().Which.Single(d => d.Id == s.Row.Id.ToString()).Title
            .Should().Be(edited.Title);
        _d1Upserts.Single(d => d.Id == s.Row.Id.ToString()).Title.Should().Be(edited.Title);
        _shortLinkRestores.Should().ContainSingle().Which.Episode.Title.Should().Be(edited.Title);
        _episodes.SavedEpisodes.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "Removing the proof from the target is the last step: when it gives up, search, D1 and the short link were already restored and the proof is still there, so a re-send re-runs them rather than reading as AlreadyRestored (RPP #1876).")]
    public async Task proof_removal_is_the_commit_point_and_comes_last()
    {
        // Arrange
        var s = Attached(EpisodeAttachKind.YouTubeAlternate, EpisodeAttachTargetKind.NewsReport);
        _newsReplaceFailures = 3;

        // Act
        var failed = await Restore(s, EpisodeAttachKind.YouTubeAlternate, EpisodeAttachTargetKind.NewsReport);
        var resumed = await Restore(s, EpisodeAttachKind.YouTubeAlternate, EpisodeAttachTargetKind.NewsReport);

        // Assert
        failed.Status.Should().Be(EpisodeAttachRestoreStatus.Failed);
        resumed.Status.Should().Be(EpisodeAttachRestoreStatus.Accepted);
        _uploads.Should().HaveCount(2);
        _shortLinkRestores.Should().HaveCount(2);
        _d1Upserts.Count(d => d.Id == s.Row.Id.ToString()).Should().Be(2);
        _news!.AdditionalYouTube.Should().ContainSingle();
    }

    [Fact(DisplayName =
        "Route ids that differ from the row's id or podcastId are a 400 and write nothing (RPP #1876).")]
    public async Task route_ids_that_differ_from_the_row_are_a_bad_request()
    {
        // Arrange
        var s = Attached(EpisodeAttachKind.YouTubeAlternate, EpisodeAttachTargetKind.NewsReport);

        // Act
        var differentEpisode = await Restore(s, EpisodeAttachKind.YouTubeAlternate,
            EpisodeAttachTargetKind.NewsReport, episodeId: _fixture.CreateGuid());
        var differentPodcast = await Restore(s, EpisodeAttachKind.YouTubeAlternate,
            EpisodeAttachTargetKind.NewsReport, podcastId: _fixture.CreateGuid());

        // Assert
        differentEpisode.Status.Should().Be(EpisodeAttachRestoreStatus.BadRequest);
        differentEpisode.Error.Should().Contain("route");
        differentPodcast.Status.Should().Be(EpisodeAttachRestoreStatus.BadRequest);
        differentPodcast.Error.Should().Contain("route");
        AssertNothingWritten();
    }

    [Fact(DisplayName =
        "A removed row is a 400 and writes nothing (RPP #1876).")]
    public async Task a_removed_row_is_a_bad_request()
    {
        // Arrange
        var s = Attached(EpisodeAttachKind.YouTubeAlternate, EpisodeAttachTargetKind.NewsReport);
        var removedRow = Clone(s.Row);
        removedRow.Removed = true;
        var dump = JsonSerializer.SerializeToElement(removedRow, _jsonOptions.GetJsonSerializerOptions());

        // Act
        var result = await Restore(s, EpisodeAttachKind.YouTubeAlternate, EpisodeAttachTargetKind.NewsReport, dump: dump);

        // Assert
        result.Status.Should().Be(EpisodeAttachRestoreStatus.BadRequest);
        result.Error.Should().Contain("removed");
        AssertNothingWritten();
    }

    [Fact(DisplayName =
        "A body whose episode is not an episode row is a 400 and writes nothing (RPP #1876).")]
    public async Task a_body_that_is_not_an_episode_is_a_bad_request()
    {
        // Arrange
        var s = Attached(EpisodeAttachKind.YouTubeAlternate, EpisodeAttachTargetKind.NewsReport);

        // Act
        var result = await Restore(s, EpisodeAttachKind.YouTubeAlternate, EpisodeAttachTargetKind.NewsReport,
            dump: JsonSerializer.SerializeToElement("not an episode"));

        // Assert
        result.Status.Should().Be(EpisodeAttachRestoreStatus.BadRequest);
        AssertNothingWritten();
    }

    [Fact(DisplayName =
        "A removed target is a 400 and is not changed (RPP #1876).")]
    public async Task a_removed_target_is_a_bad_request()
    {
        // Arrange
        var s = Attached(EpisodeAttachKind.YouTubeAlternate, EpisodeAttachTargetKind.NewsReport);
        _news!.Removed = true;

        // Act
        var result = await Restore(s, EpisodeAttachKind.YouTubeAlternate, EpisodeAttachTargetKind.NewsReport);

        // Assert
        result.Status.Should().Be(EpisodeAttachRestoreStatus.BadRequest);
        result.Error.Should().Contain("removed");
        AssertNothingWritten();
    }

    [Fact(DisplayName =
        "A missing podcast is a 404 and writes nothing (RPP #1876).")]
    public async Task a_missing_podcast_is_not_found()
    {
        // Arrange
        var s = Attached(EpisodeAttachKind.YouTubeAlternate, EpisodeAttachTargetKind.NewsReport);
        var unknownPodcast = Clone(s.Row);
        unknownPodcast.PodcastId = _fixture.CreateGuid();
        var dump = JsonSerializer.SerializeToElement(unknownPodcast, _jsonOptions.GetJsonSerializerOptions());

        // Act
        var result = await Restore(s, EpisodeAttachKind.YouTubeAlternate, EpisodeAttachTargetKind.NewsReport,
            podcastId: unknownPodcast.PodcastId, dump: dump);

        // Assert
        result.Status.Should().Be(EpisodeAttachRestoreStatus.NotFound);
        result.Error.Should().Contain("Podcast");
        AssertNothingWritten();
    }

    [Fact(DisplayName =
        "A missing target is a 404 and writes nothing (RPP #1876).")]
    public async Task a_missing_target_is_not_found()
    {
        // Arrange
        var s = Attached(EpisodeAttachKind.YouTubeAlternate, EpisodeAttachTargetKind.NewsReport);

        // Act
        var result = await Restore(s, EpisodeAttachKind.YouTubeAlternate, EpisodeAttachTargetKind.NewsReport,
            targetId: _fixture.CreateGuid());

        // Assert
        result.Status.Should().Be(EpisodeAttachRestoreStatus.NotFound);
        result.Error.Should().Contain("Target");
        AssertNothingWritten();
    }

    [Fact(DisplayName =
        "A concurrent write on the target is retried on an ETag mismatch: the first replace fails, the second succeeds, and the alternate is removed (RPP #1876).")]
    public async Task an_etag_conflict_is_retried()
    {
        // Arrange
        var s = Attached(EpisodeAttachKind.YouTubeAlternate, EpisodeAttachTargetKind.NewsReport);
        _newsReplaceFailures = 1;

        // Act
        var result = await Restore(s, EpisodeAttachKind.YouTubeAlternate, EpisodeAttachTargetKind.NewsReport);

        // Assert
        result.Status.Should().Be(EpisodeAttachRestoreStatus.Accepted);
        _newsReplaces.Should().Be(2);
        _news!.AdditionalYouTube.Should().ContainSingle(a => a.SourceEpisodeId == s.DecoyAlternateSource);
    }

    [Fact(DisplayName =
        "The undo gives up with a 500 after three ETag mismatches, keeps the episode row, and leaves the proof on the target so a re-send resumes (RPP #1876).")]
    public async Task etag_conflicts_give_up_after_three_attempts_keeping_the_row()
    {
        // Arrange
        var s = Attached(EpisodeAttachKind.YouTubeAlternate, EpisodeAttachTargetKind.NewsReport);
        _newsReplaceFailures = 10;

        // Act
        var failed = await Restore(s, EpisodeAttachKind.YouTubeAlternate, EpisodeAttachTargetKind.NewsReport);

        // Assert
        failed.Status.Should().Be(EpisodeAttachRestoreStatus.Failed);
        _newsReplaces.Should().Be(3);
        _news!.AdditionalYouTube.Should().HaveCount(2, "the proof stays on the target so a re-send resumes");
        _episodes.GetStored(s.Row.Id).Should().NotBeNull();
    }

    [Fact(DisplayName =
        "An Azure search failure returns a failure with failureIndexing and keeps the row, and a re-send completes the undo (RPP #1876).")]
    public async Task search_failure_keeps_the_row_and_a_resend_completes()
    {
        // Arrange
        var s = Attached(EpisodeAttachKind.YouTubeAlternate, EpisodeAttachTargetKind.NewsReport);
        _searchUploadSucceeds = false;

        // Act
        var failed = await Restore(s, EpisodeAttachKind.YouTubeAlternate, EpisodeAttachTargetKind.NewsReport);
        _searchUploadSucceeds = true;
        var resumed = await Restore(s, EpisodeAttachKind.YouTubeAlternate, EpisodeAttachTargetKind.NewsReport);

        // Assert
        failed.Status.Should().Be(EpisodeAttachRestoreStatus.Failed);
        failed.FailureIndexing.Should().BeTrue();
        _newsReplaces.Should().Be(1, "the proof was removed once, by the resend, not by the failed push");
        resumed.Status.Should().Be(EpisodeAttachRestoreStatus.Accepted);
        _episodes.SavedEpisodes.Should().ContainSingle("the resend does not save the row again");
        _shortLinkRestores.Should().ContainSingle();
    }

    [Theory(DisplayName =
        "A D1 failure or a short-link failure never fails the undo: it stays Accepted (RPP #1876).")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task d1_and_short_link_failures_do_not_fail_the_undo(bool d1)
    {
        // Arrange
        var s = Attached(EpisodeAttachKind.YouTubeAlternate, EpisodeAttachTargetKind.NewsReport);
        if (d1)
        {
            _mocker.GetMock<ID1SearchSyncClient>()
                .Setup(c => c.UpsertDocuments(It.IsAny<IReadOnlyCollection<D1SearchDocument>>(),
                    It.IsAny<CancellationToken>()))
                .ThrowsAsync(new HttpRequestException("D1 unreachable"));
        }
        else
        {
            _mocker.GetMock<IShortnerService>()
                .Setup(x => x.Restore(It.IsAny<PodcastEpisode>()))
                .ThrowsAsync(new HttpRequestException("KV unreachable"));
        }

        // Act
        var result = await Restore(s, EpisodeAttachKind.YouTubeAlternate, EpisodeAttachTargetKind.NewsReport);

        // Assert
        result.Status.Should().Be(EpisodeAttachRestoreStatus.Accepted);
    }

    [Fact(DisplayName =
        "An undone trailer attach does not block a later attach to the same film: the undo takes no claim and a repeat undo is a no-op refusal, so the claim's TTL is the only thing left to expire (RPP #1876).")]
    public async Task undo_takes_no_trailer_claim_and_repeating_it_is_a_noop()
    {
        // Arrange
        var s = Attached(EpisodeAttachKind.FilmTrailer, EpisodeAttachTargetKind.Film);

        // Act
        var first = await Restore(s, EpisodeAttachKind.FilmTrailer, EpisodeAttachTargetKind.Film);
        var second = await Restore(s, EpisodeAttachKind.FilmTrailer, EpisodeAttachTargetKind.Film);

        // Assert
        first.Status.Should().Be(EpisodeAttachRestoreStatus.Accepted);
        second.Status.Should().Be(EpisodeAttachRestoreStatus.Conflict);
        second.Reason.Should().Be(EpisodeAttachRestoreReason.AlreadyRestored);
        _film!.Trailers.Should().ContainSingle();
    }

    [Fact(DisplayName =
        "Undoing an attach puts the dump row's tweet id and Bluesky post back on the restored episode, so a restored already-posted episode is neither tweet-ready nor Bluesky-ready (#1898).")]
    public async Task restored_row_keeps_its_tweet_and_bluesky_ids()
    {
        // Arrange
        var s = Attached(EpisodeAttachKind.YouTubeAlternate, EpisodeAttachTargetKind.NewsReport);

        // Act
        await Restore(s, EpisodeAttachKind.YouTubeAlternate, EpisodeAttachTargetKind.NewsReport);

        // Assert
        var restored = _episodes.GetStored(s.Row.Id);
        restored.TweetPost.Should().Be(s.Row.TweetPost);
        restored.BlueskyPost.Should().Be(s.Row.BlueskyPost);
        restored.Tweeted.Should().BeTrue();
        restored.BlueskyPosted.Should().BeTrue();
    }

    [Fact(DisplayName =
        "Undoing a film-trailer attach removes the trailer with the post state recorded on it, restores the row with its own state, and leaves the film unflagged, so nothing is double-flagged (#1898).")]
    public async Task trailer_undo_restores_the_row_state_and_leaves_the_film_unflagged()
    {
        // Arrange
        var s = Attached(EpisodeAttachKind.FilmTrailer, EpisodeAttachTargetKind.Film);
        _film!.Trailers!.Should().Contain(t => t.Id == s.Row.Id && t.PostState != null);

        // Act
        await Restore(s, EpisodeAttachKind.FilmTrailer, EpisodeAttachTargetKind.Film);

        // Assert
        _film!.Trailers!.Should().NotContain(t => t.Id == s.Row.Id);
        _film.Tweeted.Should().BeFalse();
        _film.BlueskyPosted.Should().BeFalse();
        _episodes.GetStored(s.Row.Id).TweetPost.Should().Be(s.Row.TweetPost);
    }

    [Fact(DisplayName =
        "Undoing an alternate attach whose target took the episode's state keeps that state on the target when the tweet's short link cannot be shown to resolve to the restored episode, so the same video is never posted twice (#1898, #1911).")]
    public async Task alternate_undo_keeps_the_carried_state_on_the_target()
    {
        // Arrange
        var s = Attached(EpisodeAttachKind.YouTubeAlternate, EpisodeAttachTargetKind.NewsReport);
        PostStateCarry.Carry(s.Row, _news!);

        // Act
        await Restore(s, EpisodeAttachKind.YouTubeAlternate, EpisodeAttachTargetKind.NewsReport);

        // Assert
        _news!.TweetPost.Should().Be(s.Row.TweetPost);
        _news.BlueskyPost.Should().Be(s.Row.BlueskyPost);
        _episodes.GetStored(s.Row.Id).Tweeted.Should().BeTrue();
    }

    private void ShortLinkResolvesTo(string value) =>
        _mocker.GetMock<IShortnerService>()
            .Setup(s => s.Read(It.IsAny<string>()))
            .ReturnsAsync(new KVRecord { Key = "k", Value = value });

    /// <summary>The value <c>Restore</c> writes for the episode's short link (same code), so the link is "restored".</summary>
    private static string RestoredLinkOf(Scenario s) =>
        ShortnerEpisodePath.For(new PodcastEpisode(s.Podcast, s.Row));

    private IPromotable TargetOf(EpisodeAttachTargetKind kind, Guid id) => kind switch
    {
        EpisodeAttachTargetKind.NewsReport => _news!,
        EpisodeAttachTargetKind.TvShowEpisode => _tv!,
        EpisodeAttachTargetKind.Film => _film!,
        _ => _episodes.GetStored(id)
    };

    private void CarryOnto(Scenario s, EpisodeAttachTargetKind kind)
    {
        switch (kind)
        {
            case EpisodeAttachTargetKind.Episode:
                var stored = _episodes.GetStored(s.TargetId);
                PostStateCarry.Carry(s.Row, stored);
                _episodes.Seed(stored);
                break;
            default:
                PostStateCarry.Carry(s.Row, TargetOf(kind, s.TargetId));
                break;
        }
    }

    [Theory(DisplayName =
        "Undoing an alternate attach on a news report, TV episode, film or podcast episode lowers the target's tweet id and Bluesky post when they equal the episode's and the tweet's short link resolves to the restored episode, because the flag stays with the item the link resolves to (#1911).")]
    [InlineData(EpisodeAttachTargetKind.NewsReport)]
    [InlineData(EpisodeAttachTargetKind.TvShowEpisode)]
    [InlineData(EpisodeAttachTargetKind.Film)]
    [InlineData(EpisodeAttachTargetKind.Episode)]
    public async Task undo_lowers_the_carried_flags_when_the_link_resolves_to_the_restored_episode(
        EpisodeAttachTargetKind kind)
    {
        // Arrange
        var s = Attached(EpisodeAttachKind.YouTubeAlternate, kind);
        CarryOnto(s, kind);
        ShortLinkResolvesTo(RestoredLinkOf(s));

        // Act
        var result = await Restore(s, EpisodeAttachKind.YouTubeAlternate, kind);

        // Assert
        result.Status.Should().Be(EpisodeAttachRestoreStatus.Accepted);
        var target = TargetOf(kind, s.TargetId);
        target.TweetPost.Should().BeNull();
        target.BlueskyPost.Should().BeNull();
        target.Tweeted.Should().BeFalse();
        AlternatesOn(kind, s.TargetId).Should().NotContain(a => a.SourceEpisodeId == s.Row.Id);
        _episodes.GetStored(s.Row.Id).TweetPost.Should().Be(s.Row.TweetPost);
    }

    [Theory(DisplayName =
        "Undoing an alternate attach keeps the target's tweet id and Bluesky post when the tweet's short link still resolves to the target, or only to a different podcast's path with the same episode id, because the link must equal the one the restore writes (#1911).")]
    [InlineData("target")]
    [InlineData("other-podcast")]
    public async Task undo_keeps_the_carried_flags_when_the_link_is_not_the_restored_episodes(string link)
    {
        // Arrange
        var s = Attached(EpisodeAttachKind.YouTubeAlternate, EpisodeAttachTargetKind.NewsReport);
        PostStateCarry.Carry(s.Row, _news!);
        ShortLinkResolvesTo(link == "target" ? $"/news/{s.TargetId}" : $"other-podcast-{s.Podcast.Id}/{s.Row.Id}");

        // Act
        var result = await Restore(s, EpisodeAttachKind.YouTubeAlternate, EpisodeAttachTargetKind.NewsReport);

        // Assert
        result.Status.Should().Be(EpisodeAttachRestoreStatus.Accepted);
        _news!.TweetPost.Should().Be(s.Row.TweetPost);
        _news.BlueskyPost.Should().Be(s.Row.BlueskyPost);
    }

    [Fact(DisplayName =
        "Undoing an alternate attach still succeeds and keeps the target's carried tweet id and Bluesky post when reading the short link throws, because an unreadable link can only suppress a post, never repeat one (#1911).")]
    public async Task undo_succeeds_and_keeps_the_flags_when_the_short_link_read_throws()
    {
        // Arrange
        var s = Attached(EpisodeAttachKind.YouTubeAlternate, EpisodeAttachTargetKind.NewsReport);
        PostStateCarry.Carry(s.Row, _news!);
        _mocker.GetMock<IShortnerService>()
            .Setup(x => x.Read(It.IsAny<string>()))
            .ThrowsAsync(new HttpRequestException("kv unavailable"));

        // Act
        var result = await Restore(s, EpisodeAttachKind.YouTubeAlternate, EpisodeAttachTargetKind.NewsReport);

        // Assert
        result.Status.Should().Be(EpisodeAttachRestoreStatus.Accepted);
        _news!.TweetPost.Should().Be(s.Row.TweetPost);
        _news.BlueskyPost.Should().Be(s.Row.BlueskyPost);
        _news.AdditionalYouTube.Should().NotContain(a => a.SourceEpisodeId == s.Row.Id);
    }

    [Fact(DisplayName =
        "Undoing an alternate attach never lowers a target flag whose id is the target's own or has no id, even when the short link resolves to the restored episode, because only an equal id proves the flag was carried (#1911).")]
    public async Task undo_keeps_the_targets_own_and_id_less_flags()
    {
        // Arrange
        var s = Attached(EpisodeAttachKind.YouTubeAlternate, EpisodeAttachTargetKind.NewsReport);
        _news!.TweetPost = _fixture.CreateTitle();
        _news.OldBlueskyPosted = true;
        var ownTweet = _news.TweetPost;
        ShortLinkResolvesTo(RestoredLinkOf(s));

        // Act
        await Restore(s, EpisodeAttachKind.YouTubeAlternate, EpisodeAttachTargetKind.NewsReport);

        // Assert
        _news.TweetPost.Should().Be(ownTweet);
        _news.BlueskyPosted.Should().BeTrue();
    }

    [Fact(DisplayName =
        "Undoing an alternate attach whose source held the legacy tweeted and bluesky flags as well as ids leaves the target tweeted and Bluesky-posted, because a legacy flag cannot be told from the target's own and is never lowered (#1911).")]
    public async Task undo_never_lowers_the_legacy_flags_the_carry_set()
    {
        // Arrange
        var s = Attached(EpisodeAttachKind.YouTubeAlternate, EpisodeAttachTargetKind.NewsReport);
        s.Row.OldTweeted = true;
        s.Row.OldBlueskyPosted = true;
        var dump = JsonSerializer.SerializeToElement(s.Row, _jsonOptions.GetJsonSerializerOptions());
        PostStateCarry.Carry(s.Row, _news!);
        ShortLinkResolvesTo(RestoredLinkOf(s));

        // Act
        var result = await Restore(s with { Dump = dump }, EpisodeAttachKind.YouTubeAlternate,
            EpisodeAttachTargetKind.NewsReport);

        // Assert
        result.Status.Should().Be(EpisodeAttachRestoreStatus.Accepted);
        _news!.OldTweeted.Should().BeTrue();
        _news.OldBlueskyPosted.Should().BeTrue();
        _news.Tweeted.Should().BeTrue();
        _news.BlueskyPosted.Should().BeTrue();
    }

    [Fact(DisplayName =
        "Undoing a film-trailer attach never releases post state from the film even when the short link resolves to the restored episode, because only an alternate attach carries state onto its target (#1911).")]
    public async Task trailer_undo_never_releases_state_from_the_film()
    {
        // Arrange
        var s = Attached(EpisodeAttachKind.FilmTrailer, EpisodeAttachTargetKind.Film);
        _film!.TweetPost = s.Row.TweetPost;
        _film.BlueskyPost = s.Row.BlueskyPost;
        ShortLinkResolvesTo(RestoredLinkOf(s));

        // Act
        var result = await Restore(s, EpisodeAttachKind.FilmTrailer, EpisodeAttachTargetKind.Film);

        // Assert
        result.Status.Should().Be(EpisodeAttachRestoreStatus.Accepted);
        _film.TweetPost.Should().Be(s.Row.TweetPost);
        _film.BlueskyPost.Should().Be(s.Row.BlueskyPost);
    }
}