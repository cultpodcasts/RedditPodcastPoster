using FluentAssertions;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Catalogue.TvShows;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.TvShows;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.TheTvdb.Clients;
using RedditPodcastPoster.TheTvdb.Models;

namespace RedditPodcastPoster.PodcastServices.Tests.BusinessRules;

/// <summary>
/// #1673 slice (a): the read-only diff of a show's TheTVDB episode list against its stored episodes. The report is
/// a dry run; nothing here writes, stages or submits.
/// </summary>
public class TvShowEpisodeListDiffRules
{
    private readonly AutoMocker _mocker = new();
    private readonly DomainTestFixture _fixture = new();
    private readonly DateOnly _today = DateOnly.FromDateTime(DomainTestFixture.UtcToday);
    private readonly TvShow _show;
    private readonly List<TheTvdbEpisode> _upstream = [];
    private readonly List<TvShowEpisode> _storedRows = [];

    public TvShowEpisodeListDiffRules()
    {
        _show = new TvShow(_fixture.CreateTitle()) { TvdbId = _fixture.CreateTvdbId() };
        _mocker.Use<TimeProvider>(TimeProvider.System);
        _mocker.GetMock<ITheTvdbClient>()
            .Setup(client => client.GetEpisodesAsync(It.IsAny<long>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => _upstream);
        _mocker.GetMock<ITvShowEpisodeRepository>()
            .Setup(repository => repository.GetByTvShowId(It.IsAny<Guid>()))
            .Returns(() => _storedRows.ToAsyncEnumerable());
    }

    private TheTvdbEpisode Aired(
        int season = 1,
        int number = 1,
        int daysAgo = 5,
        long? id = null,
        string? title = null,
        int? tmdbId = null,
        string? imdbId = null) =>
        new(id ?? _fixture.CreateTvdbId(), _show.TvdbId!.Value, title ?? _fixture.CreateTitle(), season, number, null,
            imdbId, null, tmdbId, null, null, _today.AddDays(-daysAgo));

    private static StoredTvEpisode Stored(
        long? tvdbId = null,
        int? tmdbId = null,
        string? imdbId = null,
        int? season = null,
        int? number = null,
        string title = "stored",
        DateOnly? release = null,
        bool removed = false,
        bool ignored = false) =>
        new(Guid.NewGuid(), title, release, tvdbId, tmdbId, imdbId, season, number, removed, ignored);

    private TvShowEpisodeListDiffReport Diff(
        IReadOnlyList<StoredTvEpisode>? stored = null,
        TvShowEpisodeListDiffOptions? options = null) =>
        TvShowEpisodeListDiffer.Diff(_show, _upstream, stored ?? [], options ?? new TvShowEpisodeListDiffOptions(),
            _today);

    [Fact(DisplayName =
        "An aired upstream episode that is not stored is reported as missing, with its TheTVDB id, season, number, " +
        "title and air date, because that is the artefact a curator reviews (#1673).")]
    public void aired_unstored_episode_is_reported_missing()
    {
        // Arrange
        var episode = Aired(season: 2, number: 3, daysAgo: 4);
        _upstream.Add(episode);

        // Act
        var report = Diff();

        // Assert
        report.Status.Should().Be(TvShowEpisodeListDiffStatus.Completed);
        var missing = report.Missing.Should().ContainSingle().Subject;
        missing.TvdbEpisodeId.Should().Be(episode.Id);
        missing.SeasonNumber.Should().Be(2);
        missing.EpisodeNumber.Should().Be(3);
        missing.Title.Should().Be(episode.Name);
        missing.AirDate.Should().Be(_today.AddDays(-4));
        missing.ClaimKey.Should().Be(TvShowEpisodeListDiffer.ClaimKeyFor(episode.Id));
    }

    [Fact(DisplayName =
        "A stored episode carrying the TheTVDB episode id means the upstream episode is present, so it is not " +
        "reported as missing, whatever its title, because the provider id is the strongest key.")]
    public void present_by_tvdb_id_is_not_reported()
    {
        // Arrange
        var episode = Aired();
        _upstream.Add(episode);
        var stored = Stored(tvdbId: episode.Id, title: _fixture.CreateTitle());

        // Act
        var report = Diff([stored]);

        // Assert
        report.Missing.Should().BeEmpty();
        report.Matched.Should().ContainSingle(m =>
            m.TvdbEpisodeId == episode.Id && m.StoredEpisodeId == stored.Id &&
            m.MatchKind == TvEpisodeMatchKind.TvdbId);
    }

    [Fact(DisplayName =
        "A stored episode carrying the upstream episode's TMDB id or IMDb id counts as present, because those are " +
        "provider ids the enricher stores when TheTVDB's own id is absent.")]
    public void present_by_tmdb_or_imdb_id_is_not_reported()
    {
        // Arrange
        var byTmdb = Aired(number: 1, tmdbId: _fixture.CreateTmdbId());
        var byImdb = Aired(number: 2, imdbId: _fixture.CreateImdbId());
        _upstream.AddRange([byTmdb, byImdb]);
        var storedTmdb = Stored(tmdbId: byTmdb.TmdbEpisodeId);
        var storedImdb = Stored(imdbId: byImdb.ImdbTitleId!.ToUpperInvariant());

        // Act
        var report = Diff([storedTmdb, storedImdb]);

        // Assert
        report.Missing.Should().BeEmpty();
        report.Matched.Single(m => m.TvdbEpisodeId == byTmdb.Id).MatchKind.Should().Be(TvEpisodeMatchKind.TmdbId);
        report.Matched.Single(m => m.TvdbEpisodeId == byImdb.Id).MatchKind.Should().Be(TvEpisodeMatchKind.ImdbId);
    }

    [Fact(DisplayName =
        "A stored episode with no TheTVDB id but the same season and episode number counts as present, because the " +
        "position is the fallback key when no provider id is stored.")]
    public void present_by_season_and_number_is_not_reported()
    {
        // Arrange
        var episode = Aired(season: 3, number: 7);
        _upstream.Add(episode);
        var stored = Stored(season: 3, number: 7, title: _fixture.CreateTitle());

        // Act
        var report = Diff([stored]);

        // Assert
        report.Missing.Should().BeEmpty();
        report.Matched.Single().MatchKind.Should().Be(TvEpisodeMatchKind.SeasonAndEpisodeNumber);
    }

    [Fact(DisplayName =
        "The same episode number in a different season is a different episode, so it is still reported as missing, " +
        "because a number alone is not a key.")]
    public void same_number_in_different_season_is_still_missing()
    {
        // Arrange
        var episode = Aired(season: 2, number: 1);
        _upstream.Add(episode);
        var stored = Stored(season: 1, number: 1);

        // Act
        var report = Diff([stored]);

        // Assert
        report.Missing.Should().ContainSingle(m => m.TvdbEpisodeId == episode.Id);
    }

    [Fact(DisplayName =
        "A stored episode that already carries a different TheTVDB id is a different episode, so a matching " +
        "season and number never claims the upstream episode, because the fallback keys apply only to rows with no " +
        "TheTVDB id.")]
    public void stored_row_with_other_tvdb_id_is_not_claimed_by_position()
    {
        // Arrange
        var episode = Aired(season: 1, number: 4);
        _upstream.Add(episode);
        var stored = Stored(tvdbId: _fixture.CreateTvdbId(), season: 1, number: 4);

        // Act
        var report = Diff([stored]);

        // Assert
        report.Missing.Should().ContainSingle(m => m.TvdbEpisodeId == episode.Id);
    }

    [Fact(DisplayName =
        "A title alone never matches: an upstream episode whose title equals a stored title but whose air date is " +
        "far from the stored release is still reported as missing, because title fuzz alone is not a key.")]
    public void title_alone_does_not_match()
    {
        // Arrange
        var title = _fixture.CreateTitle();
        var episode = Aired(title: title, daysAgo: 5);
        _upstream.Add(episode);
        var stored = Stored(title: title, release: _today.AddDays(-200));

        // Act
        var report = Diff([stored]);

        // Assert
        report.Missing.Should().ContainSingle(m => m.TvdbEpisodeId == episode.Id);
    }

    [Fact(DisplayName =
        "A stored row with no ids whose title equals the upstream title (ignoring case and punctuation) and whose " +
        "release is within a day of the air date counts as present, because a one-day timezone slip is expected " +
        "and the title is corroborated by the date.")]
    public void title_corroborated_by_air_date_matches()
    {
        // Arrange
        var title = _fixture.CreateTitle();
        var episode = Aired(title: title, daysAgo: 5);
        _upstream.Add(episode);
        var stored = Stored(title: title.ToUpperInvariant() + "!", release: _today.AddDays(-4));

        // Act
        var report = Diff([stored]);

        // Assert
        report.Missing.Should().BeEmpty();
        report.Matched.Single().MatchKind.Should().Be(TvEpisodeMatchKind.TitleAndAirDate);
    }

    [Theory(DisplayName =
        "A removed or ignored stored episode still counts as present, so the diff never re-reports it as missing, " +
        "because a curator removing an episode must not have it resurface as a candidate.")]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void removed_or_ignored_stored_episode_is_not_re_reported(bool removed, bool ignored)
    {
        // Arrange
        var episode = Aired();
        _upstream.Add(episode);
        var stored = Stored(tvdbId: episode.Id, removed: removed, ignored: ignored);

        // Act
        var report = Diff([stored]);

        // Assert
        report.Missing.Should().BeEmpty();
        report.Matched.Single().StoredRemovedOrIgnored.Should().BeTrue();
    }

    [Fact(DisplayName =
        "A specials episode (season 0) is not reported by default but is counted, because specials are usually " +
        "trailers and extras a curator did not ask for.")]
    public void specials_are_skipped_but_counted_by_default()
    {
        // Arrange
        _upstream.Add(Aired(season: 0, number: 1));
        _upstream.Add(Aired(season: 1, number: 1));

        // Act
        var report = Diff();

        // Assert
        report.Missing.Should().ContainSingle(m => m.SeasonNumber == 1);
        report.SpecialsSkippedCount.Should().Be(1);
    }

    [Fact(DisplayName =
        "A specials episode (season 0) is reported, flagged as a special, when specials are included, because the " +
        "curator opted in.")]
    public void specials_are_reported_flagged_when_included()
    {
        // Arrange
        _upstream.Add(Aired(season: 0, number: 1));

        // Act
        var report = Diff(options: new TvShowEpisodeListDiffOptions { IncludeSpecials = true });

        // Assert
        report.Missing.Should().ContainSingle(m => m.IsSpecial && m.SeasonNumber == 0);
        report.SpecialsSkippedCount.Should().Be(0);
    }

    [Fact(DisplayName =
        "An upstream episode that has not aired yet, or has no air date, is not a candidate but is counted, because " +
        "an episode that is not out cannot be indexed, and an undated one must never be assumed aired.")]
    public void unaired_and_undated_episodes_are_counted_not_reported()
    {
        // Arrange
        _upstream.Add(Aired(number: 1, daysAgo: -3));
        _upstream.Add(Aired(number: 2) with { AirDate = null });
        _upstream.Add(Aired(number: 3, daysAgo: 0));

        // Act
        var report = Diff();

        // Assert
        report.Missing.Should().ContainSingle(m => m.EpisodeNumber == 3);
        report.NotYetAiredCount.Should().Be(1);
        report.UndatedCount.Should().Be(1);
    }

    [Fact(DisplayName =
        "An episode whose claim key is already staged is not reported as missing but is counted, because staging it " +
        "again would duplicate a pending submission.")]
    public void already_staged_episode_is_not_reported()
    {
        // Arrange
        var episode = Aired();
        _upstream.Add(episode);
        var options = new TvShowEpisodeListDiffOptions
        {
            StagedClaimKeys = new HashSet<string> { TvShowEpisodeListDiffer.ClaimKeyFor(episode.Id) }
        };

        // Act
        var report = Diff(options: options);

        // Assert
        report.Missing.Should().BeEmpty();
        report.AlreadyStagedCount.Should().Be(1);
    }

    [Fact(DisplayName =
        "One stored row satisfies at most one upstream episode, because two upstream episodes with the same title " +
        "and air date are two episodes and one stored row must not hide the second.")]
    public void one_stored_row_matches_only_one_upstream_episode()
    {
        // Arrange
        var title = _fixture.CreateTitle();
        _upstream.Add(Aired(number: 1, title: title, daysAgo: 5));
        _upstream.Add(Aired(number: 2, title: title, daysAgo: 5));
        var stored = Stored(title: title, release: _today.AddDays(-5));

        // Act
        var report = Diff([stored]);

        // Assert
        report.Matched.Should().ContainSingle();
        report.Missing.Should().ContainSingle();
    }

    [Fact(DisplayName =
        "The service reads the upstream list for the show's TheTVDB series id and the stored episodes of that show, " +
        "and reports the aired episodes that are missing, because that is the whole dry run.")]
    public async Task service_reports_missing_from_upstream_and_stored()
    {
        // Arrange
        var present = Aired(number: 1);
        var missing = Aired(number: 2);
        _upstream.AddRange([present, missing]);
        _storedRows.Add(new TvShowEpisode(_fixture.CreateTitle()) { TvdbId = present.Id });
        var sut = _mocker.CreateInstance<TvShowEpisodeListDiff>();

        // Act
        var report = await sut.DiffAsync(_show);

        // Assert
        report.Status.Should().Be(TvShowEpisodeListDiffStatus.Completed);
        report.StoredCount.Should().Be(1);
        report.UpstreamCount.Should().Be(2);
        report.Missing.Should().ContainSingle(m => m.TvdbEpisodeId == missing.Id);
        _mocker.GetMock<ITheTvdbClient>().Verify(
            client => client.GetEpisodesAsync(_show.TvdbId!.Value, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact(DisplayName =
        "The service never writes: it saves, deletes and patches nothing, because slice (a) is a dry run and the " +
        "report is the only output.")]
    public async Task service_writes_nothing()
    {
        // Arrange
        _upstream.Add(Aired());
        var sut = _mocker.CreateInstance<TvShowEpisodeListDiff>();

        // Act
        await sut.DiffAsync(_show);

        // Assert
        var repository = _mocker.GetMock<ITvShowEpisodeRepository>();
        repository.Verify(r => r.GetByTvShowId(_show.Id), Times.Once);
        repository.VerifyNoOtherCalls();
    }

    [Fact(DisplayName =
        "A TheTVDB failure yields a UpstreamFailed result carrying the error, not an empty missing list, because an " +
        "empty list would read as 'nothing is missing' when the truth is 'unknown'.")]
    public async Task upstream_error_is_an_error_result_not_an_empty_list()
    {
        // Arrange
        var message = _fixture.CreateTitle();
        _mocker.GetMock<ITheTvdbClient>()
            .Setup(client => client.GetEpisodesAsync(It.IsAny<long>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException(message));
        var sut = _mocker.CreateInstance<TvShowEpisodeListDiff>();

        // Act
        var report = await sut.DiffAsync(_show);

        // Assert
        report.Status.Should().Be(TvShowEpisodeListDiffStatus.UpstreamFailed);
        report.IsComplete.Should().BeFalse();
        report.Error.Should().Contain(message);
        report.Missing.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "An HttpClient timeout (a TaskCanceledException while the caller's token is still live) yields an " +
        "UpstreamFailed result, not an escaping exception, because one slow TheTVDB read must not abort a whole --all run.")]
    public async Task upstream_timeout_with_live_token_is_upstream_failed()
    {
        // Arrange
        _mocker.GetMock<ITheTvdbClient>()
            .Setup(client => client.GetEpisodesAsync(It.IsAny<long>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TaskCanceledException(_fixture.CreateTitle()));
        var sut = _mocker.CreateInstance<TvShowEpisodeListDiff>();

        // Act
        var report = await sut.DiffAsync(_show, cancellationToken: CancellationToken.None);

        // Assert
        report.Status.Should().Be(TvShowEpisodeListDiffStatus.UpstreamFailed);
    }

    [Fact(DisplayName =
        "A cancelled caller token still cancels: the OperationCanceledException propagates, because cancellation is " +
        "the caller's decision and not an upstream failure.")]
    public async Task caller_cancellation_propagates()
    {
        // Arrange
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        _mocker.GetMock<ITheTvdbClient>()
            .Setup(client => client.GetEpisodesAsync(It.IsAny<long>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new OperationCanceledException(cts.Token));
        var sut = _mocker.CreateInstance<TvShowEpisodeListDiff>();

        // Act
        var act = async () => await sut.DiffAsync(_show, cancellationToken: cts.Token);

        // Assert
        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact(DisplayName =
        "A failure reading the stored episodes propagates and is never labelled UpstreamFailed, because Cosmos is " +
        "not TheTVDB and a console must not blame the provider for it.")]
    public async Task repository_failure_is_not_reported_as_upstream_failure()
    {
        // Arrange
        _upstream.Add(Aired());
        _mocker.GetMock<ITvShowEpisodeRepository>()
            .Setup(repository => repository.GetByTvShowId(It.IsAny<Guid>()))
            .Returns(ThrowingEpisodes);
        var sut = _mocker.CreateInstance<TvShowEpisodeListDiff>();

        // Act
        var act = async () => await sut.DiffAsync(_show);

        // Assert
        await act.Should().ThrowAsync<InvalidOperationException>();
    }

    [Fact(DisplayName =
        "An empty TheTVDB list is reported as UpstreamEmpty, never as a complete diff with nothing missing, because " +
        "an unknown (404) or truncated series would otherwise read as 'nothing is missing'.")]
    public async Task empty_upstream_list_is_not_a_complete_diff()
    {
        // Arrange
        _storedRows.Add(new TvShowEpisode(_fixture.CreateTitle()));
        var sut = _mocker.CreateInstance<TvShowEpisodeListDiff>();

        // Act
        var report = await sut.DiffAsync(_show);

        // Assert
        report.Status.Should().Be(TvShowEpisodeListDiffStatus.UpstreamEmpty);
        report.IsComplete.Should().BeFalse();
        report.StoredCount.Should().Be(1);
        report.Missing.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "Matching runs tier by tier across the whole list: a stored row that one upstream episode matches by TMDB id " +
        "is not consumed first by an earlier same-title same-day upstream episode, because the outcome must not " +
        "depend on upstream order.")]
    public void id_match_wins_over_an_earlier_weak_title_match()
    {
        // Arrange
        var title = _fixture.CreateTitle();
        var tmdbId = _fixture.CreateTmdbId();
        var weak = Aired(number: 1, title: title, daysAgo: 5);
        var byId = Aired(number: 2, title: title, daysAgo: 5, tmdbId: tmdbId);
        _upstream.AddRange([weak, byId]);
        var stored = Stored(tmdbId: tmdbId, title: title, release: _today.AddDays(-5));

        // Act
        var report = Diff([stored]);

        // Assert
        report.Matched.Should().ContainSingle(m => m.TvdbEpisodeId == byId.Id && m.MatchKind == TvEpisodeMatchKind.TmdbId);
        report.Missing.Should().ContainSingle(m => m.TvdbEpisodeId == weak.Id);
    }

    [Fact(DisplayName =
        "A stored row that carries another TheTVDB id is not claimed by a TMDB id match either, because it is a " +
        "different TheTVDB episode.")]
    public void row_with_other_tvdb_id_is_not_claimed_by_tmdb_id()
    {
        // Arrange
        var tmdbId = _fixture.CreateTmdbId();
        var episode = Aired(tmdbId: tmdbId);
        _upstream.Add(episode);
        var stored = Stored(tvdbId: _fixture.CreateTvdbId(), tmdbId: tmdbId);

        // Act
        var report = Diff([stored]);

        // Assert
        report.Missing.Should().ContainSingle(m => m.TvdbEpisodeId == episode.Id);
    }

    [Fact(DisplayName =
        "Among several title and date candidates the nearest release wins, because a same-title row a day away " +
        "must not take the episode from the row on the exact date.")]
    public void nearest_release_wins_the_title_tier()
    {
        // Arrange
        var title = _fixture.CreateTitle();
        _upstream.Add(Aired(title: title, daysAgo: 5));
        var farther = Stored(title: title, release: _today.AddDays(-4));
        var exact = Stored(title: title, release: _today.AddDays(-5));

        // Act
        var report = Diff([farther, exact]);

        // Assert
        report.Matched.Single().StoredEpisodeId.Should().Be(exact.Id);
    }

    [Fact(DisplayName =
        "A stored TvShowEpisode projects with no season or episode number, because the model does not store them, " +
        "so the position key is dormant in production until they are recorded.")]
    public void stored_projection_has_no_position()
    {
        // Arrange
        var episode = new TvShowEpisode(_fixture.CreateTitle());

        // Act
        var projection = StoredTvEpisode.From(episode);

        // Assert
        projection.SeasonNumber.Should().BeNull();
        projection.EpisodeNumber.Should().BeNull();
    }

    private static async IAsyncEnumerable<TvShowEpisode> ThrowingEpisodes()
    {
        await Task.Yield();
        throw new InvalidOperationException("cosmos down");
#pragma warning disable CS0162
        yield break;
#pragma warning restore CS0162
    }

    [Fact(DisplayName =
        "A show with no TheTVDB series id is skipped without calling TheTVDB, because there is no series to list.")]
    public async Task show_without_tvdb_id_is_skipped()
    {
        // Arrange
        _show.TvdbId = null;
        var sut = _mocker.CreateInstance<TvShowEpisodeListDiff>();

        // Act
        var report = await sut.DiffAsync(_show);

        // Assert
        report.Status.Should().Be(TvShowEpisodeListDiffStatus.SkippedNoTvdbId);
        _mocker.GetMock<ITheTvdbClient>().Verify(
            client => client.GetEpisodesAsync(It.IsAny<long>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact(DisplayName =
        "A removed show is skipped without calling TheTVDB, because a removed show never gains episodes.")]
    public async Task removed_show_is_skipped()
    {
        // Arrange
        _show.Removed = true;
        var sut = _mocker.CreateInstance<TvShowEpisodeListDiff>();

        // Act
        var report = await sut.DiffAsync(_show);

        // Assert
        report.Status.Should().Be(TvShowEpisodeListDiffStatus.SkippedShowRemoved);
        _mocker.GetMock<ITheTvdbClient>().Verify(
            client => client.GetEpisodesAsync(It.IsAny<long>(), It.IsAny<CancellationToken>()), Times.Never);
    }
}
