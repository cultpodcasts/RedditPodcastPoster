using System.Linq.Expressions;
using Azure;
using Azure.Search.Documents;
using Azure.Search.Documents.Models;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Moq.AutoMock;
using Api.Models;
using Api.Services.Catalogue;
using RedditPodcastPoster.CloudflareRedirect.Models;
using RedditPodcastPoster.CloudflareRedirect.Services;
using RedditPodcastPoster.ContentPublisher.Publishers;
using RedditPodcastPoster.Models.Services;
using RedditPodcastPoster.EntitySearchIndexer.Models;
using RedditPodcastPoster.Episodes.TestSupport.Fakes;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Models.Cosmos;
using RedditPodcastPoster.Models.Films;
using RedditPodcastPoster.Models.News;
using RedditPodcastPoster.Models.TvShows;
using RedditPodcastPoster.Persistence.Abstractions.FileKeys;
using RedditPodcastPoster.Persistence.FileKeys;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.Search.Models;
using RedditPodcastPoster.UrlShortening.Extensions;
using Xunit;
using SearchDocument = Azure.Search.Documents.Models.SearchDocument;

namespace FunctionHost.Tests.Api.Services.Catalogue;

public class CatalogueRenameRules
{
    private const string OldName = "Synthetic Evening News";
    private const string NewName = "Synthetic Night News";

    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private readonly SearchCleanupMock _cleanup = new();
    private readonly Mock<SearchClient> _searchClient = new();
    private readonly List<(string Field, string Value, string[] Keys)> _merges = [];
    private readonly Dictionary<string, int> _mergeStatus = [];
    private readonly List<CatalogueRedirect> _redirects = [];
    private readonly List<string> _saveOrder = [];

    private readonly List<NewsOrganisation> _organisations = [];
    private readonly List<NewsReport> _reports = [];
    private readonly List<NewsShow> _newsShows = [];
    private readonly List<(Guid Id, string Name)> _newsShowNamePatches = [];
    private readonly List<(Guid Id, string Name, string FileKey)> _newsShowRenamePatches = [];
    private readonly HashSet<Guid> _deletedNewsShowIds = [];
    private readonly List<TvShow> _shows = [];
    private readonly List<TvShowEpisode> _episodes = [];
    private readonly List<Film> _films = [];

    public CatalogueRenameRules()
    {
        _mocker.Use(NullLogger<CatalogueRenameService>.Instance);
        _mocker.Use(_cleanup.Cleanup);
        _searchClient
            .Setup(c => c.MergeDocumentsAsync(
                It.IsAny<IEnumerable<SearchDocument>>(), It.IsAny<IndexDocumentsOptions>(), It.IsAny<CancellationToken>()))
            .Returns<IEnumerable<SearchDocument>, IndexDocumentsOptions, CancellationToken>((documents, _, _) =>
            {
                var docs = documents.ToArray();
                var field = docs[0].Keys.Single(k => k != "id");
                _merges.Add((field, (string)docs[0][field], docs.Select(d => (string)d["id"]).ToArray()));
                var results = docs.Select(d =>
                {
                    var key = (string)d["id"];
                    var status = _mergeStatus.GetValueOrDefault(key, 200);
                    return SearchModelFactory.IndexingResult(key, status == 200 ? null : "synthetic", status == 200, status);
                }).ToList();
                return Task.FromResult(Response.FromValue(SearchModelFactory.IndexDocumentsResult(results),
                    Mock.Of<Response>()));
            });
        _mocker.Use(new PlayableSearchRename(_searchClient.Object, NullLogger<PlayableSearchRename>.Instance));

        _mocker.GetMock<IRedirectService>()
            .Setup(r => r.CreateCatalogueRedirect(It.IsAny<CatalogueRedirect>()))
            .Callback<CatalogueRedirect>(redirect =>
            {
                _saveOrder.Add("redirect");
                _redirects.Add(redirect);
            })
            .ReturnsAsync(true);
        _mocker.GetMock<IRedirectService>()
            .Setup(r => r.IsCatalogueRedirectSafe(It.IsAny<CatalogueRedirect>()))
            .ReturnsAsync(true);

        Filterable<INewsOrganisationRepository, NewsOrganisation>(_organisations);
        Filterable<ITvShowRepository, TvShow>(_shows);
        Filterable<IFilmRepository, Film>(_films);
        Filterable<INewsShowRepository, NewsShow>(_newsShows);
        _mocker.Use<IFileKeyClaimStore>(new InMemoryFileKeyClaimStore());
        _mocker.Use<IFileKeyAllocator>(_mocker.CreateInstance<FileKeyAllocator>());

        var organisations = _mocker.GetMock<INewsOrganisationRepository>();
        organisations.Setup(r => r.GetNewsOrganisation(It.IsAny<Guid>()))
            .ReturnsAsync((Guid id) => _organisations.SingleOrDefault(x => x.Id == id));
        organisations.Setup(r => r.Save(It.IsAny<NewsOrganisation>()))
            .Callback<NewsOrganisation>(_ => _saveOrder.Add("parent")).Returns(Task.CompletedTask);
        var reports = _mocker.GetMock<INewsReportRepository>();
        reports.Setup(r => r.GetByNewsOrganisationId(It.IsAny<Guid>()))
            .Returns((Guid id) => _reports.Where(x => x.NewsOrganisationId == id).ToAsyncEnumerable());
        reports.Setup(r => r.Save(It.IsAny<IEnumerable<NewsReport>>()))
            .Callback<IEnumerable<NewsReport>>(batch => _saveOrder.Add($"children:{batch.Count()}"))
            .Returns(Task.CompletedTask);

        var newsShows = _mocker.GetMock<INewsShowRepository>();
        newsShows.Setup(r => r.GetByNewsOrganisationId(It.IsAny<Guid>()))
            .Returns((Guid id) => _newsShows.Where(x => x.NewsOrganisationId == id).ToAsyncEnumerable());
        newsShows.Setup(r => r.PatchNewsOrganisationName(It.IsAny<Guid>(), It.IsAny<string>()))
            .ReturnsAsync((Guid id, string name) =>
            {
                if (_deletedNewsShowIds.Contains(id))
                {
                    return false;
                }

                _newsShowNamePatches.Add((id, name));
                _newsShows.Single(x => x.Id == id).NewsOrganisationName = name;
                return true;
            });

        newsShows.Setup(r => r.GetNewsShow(It.IsAny<Guid>()))
            .ReturnsAsync((Guid id) => _newsShows.SingleOrDefault(x => x.Id == id));
        newsShows.Setup(r => r.PatchRename(It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<string>()))
            .ReturnsAsync((Guid id, string name, string fileKey) =>
            {
                var stored = _newsShows.Single(x => x.Id == id);
                stored.Name = name;
                stored.FileKey = fileKey;
                _newsShowRenamePatches.Add((id, name, fileKey));
                _saveOrder.Add("parent");
                return true;
            });
        reports.Setup(r => r.GetByNewsOrganisationId(
                It.IsAny<Guid>(), It.IsAny<Expression<Func<NewsReport, bool>>>()))
            .Returns((Guid id, Expression<Func<NewsReport, bool>> selector) =>
                _reports.Where(x => x.NewsOrganisationId == id).Where(selector.Compile()).ToAsyncEnumerable());

        var shows = _mocker.GetMock<ITvShowRepository>();
        shows.Setup(r => r.GetTvShow(It.IsAny<Guid>()))
            .ReturnsAsync((Guid id) => _shows.SingleOrDefault(x => x.Id == id));
        shows.Setup(r => r.Update(It.IsAny<Guid>(), It.IsAny<Func<TvShow, bool>>()))
            .Returns<Guid, Func<TvShow, bool>>((id, mutate) =>
            {
                var show = _shows.Single(x => x.Id == id);
                mutate(show);
                _saveOrder.Add("parent");
                return Task.FromResult<TvShow?>(show);
            });
        var episodes = _mocker.GetMock<ITvShowEpisodeRepository>();
        episodes.Setup(r => r.GetByTvShowId(It.IsAny<Guid>()))
            .Returns((Guid id) => _episodes.Where(x => x.TvShowId == id).ToAsyncEnumerable());
        episodes.Setup(r => r.Save(It.IsAny<IEnumerable<TvShowEpisode>>()))
            .Callback<IEnumerable<TvShowEpisode>>(batch => _saveOrder.Add($"children:{batch.Count()}"))
            .Returns(Task.CompletedTask);

        var films = _mocker.GetMock<IFilmRepository>();
        films.Setup(r => r.GetFilm(It.IsAny<Guid>()))
            .ReturnsAsync((Guid id) => _films.SingleOrDefault(x => x.Id == id));
        films.Setup(r => r.Update(It.IsAny<Guid>(), It.IsAny<Func<Film, bool>>()))
            .Returns<Guid, Func<Film, bool>>((id, mutate) =>
            {
                var film = _films.Single(x => x.Id == id);
                mutate(film);
                _saveOrder.Add("parent");
                return Task.FromResult<Film?>(film);
            });
    }

    private void Filterable<TRepository, TEntity>(List<TEntity> store)
        where TRepository : class, IFilterableRepository<TEntity>
    {
        var repository = _mocker.GetMock<TRepository>();
        repository
            .Setup(r => r.GetAllBy(It.IsAny<Expression<Func<TEntity, bool>>>()))
            .Returns((Expression<Func<TEntity, bool>> selector) => store.Where(selector.Compile()).ToAsyncEnumerable());
        repository
            .Setup(r => r.GetAllBy(
                It.IsAny<Expression<Func<TEntity, bool>>>(),
                It.IsAny<Expression<Func<TEntity, string>>>()))
            .Returns((Expression<Func<TEntity, bool>> selector, Expression<Func<TEntity, string>> projection) =>
                store.Where(selector.Compile()).Select(projection.Compile()).ToAsyncEnumerable());
    }

    private CatalogueRenameService Service => _mocker.CreateInstance<CatalogueRenameService>();

    private NewsOrganisation AddOrganisation(string name = OldName)
    {
        var organisation = new NewsOrganisation(name) { Id = _fixture.CreateGuid() };
        _organisations.Add(organisation);
        return organisation;
    }

    private NewsReport AddReport(NewsOrganisation organisation, bool removed = false)
    {
        var report = new NewsReport(_fixture.CreateTitle()) { Id = _fixture.CreateGuid(), Removed = removed };
        report.SetNewsOrganisationProperties(organisation);
        _reports.Add(report);
        return report;
    }

    private TvShow AddShow(string name)
    {
        var show = new TvShow(name) { Id = _fixture.CreateGuid() };
        _shows.Add(show);
        return show;
    }

    private TvShowEpisode AddEpisode(TvShow show)
    {
        var episode = new TvShowEpisode(_fixture.CreateTitle()) { Id = _fixture.CreateGuid() };
        episode.SetTvShowProperties(show);
        _episodes.Add(episode);
        return episode;
    }

    private Film AddFilm(string name)
    {
        var film = new Film(name) { Id = _fixture.CreateGuid() };
        _films.Add(film);
        return film;
    }

    [Fact(DisplayName =
        "Renaming a news organisation records the redirect news/{old} -> {new}, copies the name onto every report " +
        "(children saved before the parent), patches seriesName on the reports' search documents and keeps the fileKey, " +
        "because that is what a podcast rename does for its episodes.")]
    public async Task news_organisation_rename_redirects_and_propagates()
    {
        // Arrange
        var organisation = AddOrganisation();
        var fileKey = organisation.FileKey;
        var live = AddReport(organisation);
        var removed = AddReport(organisation, removed: true);

        // Act
        var result = await Service.RenameNewsOrganisation(
            new CatalogueRenameCommand(organisation.Id.ToString(), $"  {NewName} "), CancellationToken.None);

        // Assert
        result.Status.Should().Be(CatalogueRenameStatus.Ok);
        result.SearchIndexer!.IndexerState.Should().Be(IndexerState.Executed);
        _redirects.Should().ContainSingle().Which.Should()
            .Be(new CatalogueRedirect(CatalogueRedirectKind.NewsOrganisation, OldName, NewName));
        _redirects[0].Key.Should().Be($"news/{OldName}");
        organisation.Name.Should().Be(NewName);
        organisation.FileKey.Should().Be(fileKey);
        live.NewsOrganisationName.Should().Be(NewName);
        removed.NewsOrganisationName.Should().Be(NewName);
        removed.Removed.Should().BeTrue();
        _saveOrder.Should().Equal("children:2", "redirect", "parent");
        _merges.Should().ContainSingle();
        _merges[0].Field.Should().Be("seriesName");
        _merges[0].Value.Should().Be(NewName);
        _merges[0].Keys.Should().BeEquivalentTo([live.Id.ToString(), removed.Id.ToString()]);
    }

    [Fact(DisplayName =
        "Renaming a news organisation re-projects its show reports too: the new organisation name is copied onto the " +
        "show report and the report is saved in the same cascade batch (children before parent, the write that bumps " +
        "_ts for the D1 pull), while the report keeps its show pair and the show's own search terms and language, " +
        "because a show report's parent projection belongs to the show (#1616 slice 4).")]
    public async Task news_organisation_rename_reprojects_and_saves_show_reports()
    {
        // Arrange
        var organisation = AddOrganisation();
        var show = new NewsShow(_fixture.CreateTitle())
        {
            Id = _fixture.CreateGuid(),
            NewsOrganisationId = organisation.Id,
            NewsOrganisationName = organisation.Name,
            SearchTerms = _fixture.CreateTitle(),
            Language = _fixture.CreateTitle()
        };
        _newsShows.Add(show);
        var showReport = AddReport(organisation);
        showReport.SetNewsShowProperties(show, organisation.Removed);
        var deskReport = AddReport(organisation);

        // Act
        var result = await Service.RenameNewsOrganisation(
            new CatalogueRenameCommand(organisation.Id.ToString(), NewName), CancellationToken.None);

        // Assert
        result.Status.Should().Be(CatalogueRenameStatus.Ok);
        showReport.NewsOrganisationName.Should().Be(NewName);
        deskReport.NewsOrganisationName.Should().Be(NewName);
        showReport.NewsShowId.Should().Be(show.Id);
        showReport.NewsShowName.Should().Be(show.Name);
        showReport.PublisherSearchTerms.Should().Be(show.SearchTerms);
        showReport.PublisherLanguage.Should().Be(show.Language);
        _saveOrder.Should().Equal("children:2", "redirect", "parent");
        _merges.Single().Keys.Should().BeEquivalentTo([showReport.Id.ToString(), deskReport.Id.ToString()]);
    }

    [Fact(DisplayName =
        "Renaming a news organisation moves its show reports' nested site link to the new outlet, /news/{newOutlet}/{show}/{id}, and patches seriesName (the outlet segment of the search card path) on the show report's search document, keeping the show segment, because #1652 nests a show under its outlet and the outlet name is the organisation's.")]
    public async Task news_organisation_rename_moves_show_report_links_to_the_new_outlet()
    {
        // Arrange
        var organisation = AddOrganisation();
        var show = new NewsShow(_fixture.CreateTitle())
        {
            Id = _fixture.CreateGuid(),
            NewsOrganisationId = organisation.Id,
            NewsOrganisationName = organisation.Name
        };
        _newsShows.Add(show);
        var showReport = AddReport(organisation);
        showReport.SetNewsShowProperties(show, organisation.Removed);
        var linkBefore = CataloguePlayableSiteLink.For(CatalogueParentKindMapper.ToPostProjection(showReport, show));

        // Act
        var result = await Service.RenameNewsOrganisation(
            new CatalogueRenameCommand(organisation.Id.ToString(), NewName), CancellationToken.None);
        var linkAfter = CataloguePlayableSiteLink.For(CatalogueParentKindMapper.ToPostProjection(showReport, show));

        // Assert
        result.Status.Should().Be(CatalogueRenameStatus.Ok);
        linkBefore.AbsolutePath.Should().StartWith("/news/" + Uri.EscapeDataString(OldName) + "/");
        linkAfter.AbsolutePath.Should().Be(
            CatalogueShortId.NewsShowReportPath(NewName, show.Name, showReport.Id));
        _merges.Single().Field.Should().Be("seriesName");
        _merges.Single().Value.Should().Be(NewName);
        _merges.Single().Keys.Should().Equal(showReport.Id.ToString());
    }

    private NewsShow AddNewsShow(NewsOrganisation organisation, string? organisationName = null)
    {
        var show = new NewsShow(_fixture.CreateTitle())
        {
            Id = _fixture.CreateGuid(),
            NewsOrganisationId = organisation.Id,
            NewsOrganisationName = organisationName ?? organisation.Name
        };
        _newsShows.Add(show);
        return show;
    }

    [Fact(DisplayName =
        "Renaming a news organisation copies the new name onto the denormalised newsOrganisationName of each of its news " +
        "shows (and the show reports see it), leaving another organisation's shows alone, because a show's published " +
        "name, API view and new reports all read that copy (#1650).")]
    public async Task news_organisation_rename_syncs_its_news_shows()
    {
        // Arrange
        var organisation = AddOrganisation();
        var first = AddNewsShow(organisation);
        var second = AddNewsShow(organisation);
        var showReport = AddReport(organisation);
        showReport.SetNewsShowProperties(first, organisation.Removed);
        var otherOrganisation = AddOrganisation(_fixture.CreateTitleNotContainedIn(OldName));
        var otherShow = AddNewsShow(otherOrganisation);
        var otherName = otherShow.NewsOrganisationName;

        // Act
        var result = await Service.RenameNewsOrganisation(
            new CatalogueRenameCommand(organisation.Id.ToString(), NewName), CancellationToken.None);

        // Assert
        result.Status.Should().Be(CatalogueRenameStatus.Ok);
        _newsShowNamePatches.Should().BeEquivalentTo([(first.Id, NewName), (second.Id, NewName)]);
        first.NewsOrganisationName.Should().Be(NewName);
        second.NewsOrganisationName.Should().Be(NewName);
        showReport.NewsOrganisationName.Should().Be(NewName);
        otherShow.NewsOrganisationName.Should().Be(otherName);
    }

    [Fact(DisplayName =
        "Retrying a news organisation rename that already took effect on the organisation patches only the news shows " +
        "still holding the old name and records no new redirect, and a further retry patches nothing, because a rename " +
        "that stopped part-way must finish on retry and a finished one must stay a no-op (#1650).")]
    public async Task news_organisation_rename_retry_patches_only_stale_news_shows()
    {
        // Arrange
        var organisation = AddOrganisation(NewName);
        var stale = AddNewsShow(organisation, OldName);
        var inSync = AddNewsShow(organisation);
        var command = new CatalogueRenameCommand(organisation.Id.ToString(), NewName);

        // Act
        var retry = await Service.RenameNewsOrganisation(command, CancellationToken.None);
        var patchesAfterRetry = _newsShowNamePatches.ToList();
        var furtherRetry = await Service.RenameNewsOrganisation(command, CancellationToken.None);

        // Assert
        retry.Status.Should().Be(CatalogueRenameStatus.Ok);
        furtherRetry.Status.Should().Be(CatalogueRenameStatus.Ok);
        patchesAfterRetry.Should().Equal([(stale.Id, NewName)]);
        _newsShowNamePatches.Should().Equal(patchesAfterRetry);
        stale.NewsOrganisationName.Should().Be(NewName);
        inSync.NewsOrganisationName.Should().Be(NewName);
        _redirects.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "Renaming a news organisation writes each news show only through the single-field name patch, so the " +
        "indexer's lastIndexed and latestReleased written after the rename read the show are still stored afterwards, " +
        "and no full-document save of the show is made, because a save of the stale read would clobber them (#1650).")]
    public async Task news_organisation_rename_does_not_clobber_concurrent_indexer_fields()
    {
        // Arrange
        var organisation = AddOrganisation();
        var stored = AddNewsShow(organisation);
        stored.LastIndexed = DomainTestFixture.UtcDaysAgo(3);
        stored.LatestReleased = DomainTestFixture.UtcDaysAgo(4);
        var indexedLater = DomainTestFixture.UtcDaysAgo(0);
        var releasedLater = DomainTestFixture.UtcDaysAgo(1);
        _mocker.GetMock<INewsShowRepository>()
            .Setup(r => r.GetByNewsOrganisationId(It.IsAny<Guid>()))
            .Returns((Guid _) =>
            {
                var staleRead = new NewsShow(stored.Name)
                {
                    Id = stored.Id,
                    NewsOrganisationId = stored.NewsOrganisationId,
                    NewsOrganisationName = stored.NewsOrganisationName,
                    LastIndexed = stored.LastIndexed,
                    LatestReleased = stored.LatestReleased
                };
                stored.LastIndexed = indexedLater;
                stored.LatestReleased = releasedLater;
                return new[] { staleRead }.ToAsyncEnumerable();
            });

        // Act
        var result = await Service.RenameNewsOrganisation(
            new CatalogueRenameCommand(organisation.Id.ToString(), NewName), CancellationToken.None);

        // Assert
        result.Status.Should().Be(CatalogueRenameStatus.Ok);
        stored.NewsOrganisationName.Should().Be(NewName);
        stored.LastIndexed.Should().Be(indexedLater);
        stored.LatestReleased.Should().Be(releasedLater);
        _mocker.GetMock<INewsShowRepository>().Verify(r => r.Save(It.IsAny<NewsShow>()), Times.Never);
    }

    [Fact(DisplayName =
        "Renaming a news organisation still completes when one of its news shows was deleted after the shows were " +
        "read, and still syncs the others, because a show that is gone needs no name copy (#1650).")]
    public async Task news_organisation_rename_skips_a_news_show_deleted_mid_rename()
    {
        // Arrange
        var organisation = AddOrganisation();
        var gone = AddNewsShow(organisation);
        var kept = AddNewsShow(organisation);
        _deletedNewsShowIds.Add(gone.Id);

        // Act
        var result = await Service.RenameNewsOrganisation(
            new CatalogueRenameCommand(organisation.Id.ToString(), NewName), CancellationToken.None);

        // Assert
        result.Status.Should().Be(CatalogueRenameStatus.Ok);
        _newsShowNamePatches.Should().Equal([(kept.Id, NewName)]);
        organisation.Name.Should().Be(NewName);
    }

    [Fact(DisplayName =
        "Renaming a TV show by its percent-encoded route name (any case) records tv/{old} -> {new}, copies the name onto every episode's " +
        "tvShowName and patches seriesName in search.")]
    public async Task tv_show_rename_by_name()
    {
        // Arrange
        var show = AddShow("Synthetic Drama");
        var episode = AddEpisode(show);

        // Act
        var result = await Service.RenameTvShow(
            new CatalogueRenameCommand("synthetic%20drama", "Synthetic Drama Revisited"), CancellationToken.None);

        // Assert
        result.Status.Should().Be(CatalogueRenameStatus.Ok);
        _redirects.Single().Key.Should().Be("tv/Synthetic Drama");
        _redirects.Single().NewName.Should().Be("Synthetic Drama Revisited");
        show.Name.Should().Be("Synthetic Drama Revisited");
        episode.TvShowName.Should().Be("Synthetic Drama Revisited");
        _merges.Single().Field.Should().Be("seriesName");
        _merges.Single().Keys.Should().Equal(episode.Id.ToString());
    }

    [Theory(DisplayName =
        "Renaming a TV show that has watch links publishes them again, because the public page finds them by show name; a show with none publishes nothing (RPP #1895).")]
    [InlineData(true, 1)]
    [InlineData(false, 0)]
    public async Task tv_show_rename_republishes_watch_links(bool hasLinks, int publishes)
    {
        // Arrange
        var show = AddShow("Synthetic Drama");
        if (hasLinks)
        {
            show.Services = new Dictionary<string, ServiceLink>
            {
                ["netflix"] = new() { Url = new Uri("https://www.netflix.com/title/81000001") }
            };
        }

        // Act
        await Service.RenameTvShow(
            new CatalogueRenameCommand(show.Id.ToString(), "Synthetic Drama Revisited"), CancellationToken.None);

        // Assert
        _mocker.GetMock<ITvShowLinksPublisher>()
            .Verify(p => p.PublishTvShowLinks(It.IsAny<CancellationToken>()), Times.Exactly(publishes));
    }

    [Fact(DisplayName =
        "Renaming a film records film/{old} -> {new} and patches only its own search title, because a film is standalone.")]
    public async Task film_rename_patches_title()
    {
        // Arrange
        var film = AddFilm("Synthetic Feature");

        // Act
        var result = await Service.RenameFilm(
            new CatalogueRenameCommand(film.Id.ToString(), "Synthetic Feature: Director's Cut"), CancellationToken.None);

        // Assert
        result.Status.Should().Be(CatalogueRenameStatus.Ok);
        _redirects.Single().Key.Should().Be("film/Synthetic Feature");
        film.Name.Should().Be("Synthetic Feature: Director's Cut");
        _saveOrder.Should().Equal("redirect", "parent");
        _merges.Single().Field.Should().Be("title");
        _merges.Single().Keys.Should().Equal(film.Id.ToString());
    }

    [Fact(DisplayName =
        "Renaming a film keeps a trailer attached while the rename is in flight, because the film is re-read and replaced with its ETag and the episode row for that trailer is already deleted.")]
    public async Task film_rename_keeps_a_trailer_attached_concurrently()
    {
        // Arrange
        var film = AddFilm("Synthetic Feature");
        var trailer = new FilmTrailer
        {
            Id = _fixture.CreateGuid(),
            Title = _fixture.CreateTitle(),
            Url = new Uri($"https://www.youtube.com/watch?v={_fixture.CreateYouTubeId()}"),
            Length = _fixture.CreateDuration()
        };
        var newName = "Synthetic Feature Restored";
        var stored = CopyFilm(film);
        var etag = "first";
        Film? saved = null;
        _mocker.GetMock<IFilmRepository>()
            .Setup(r => r.Update(film.Id, It.IsAny<Func<Film, bool>>()))
            .Returns<Guid, Func<Film, bool>>((id, mutate) => FilmDocumentUpdate.Apply(
                id,
                mutate,
                _ => Task.FromResult<FilmVersion?>(new FilmVersion(CopyFilm(stored), etag)),
                (candidate, match) =>
                {
                    if (match != etag)
                    {
                        return Task.FromResult(false);
                    }

                    if (stored.Trailers is not { Count: > 0 })
                    {
                        stored = CopyFilm(stored);
                        stored.Trailers = [trailer];
                        etag = "attached";
                        return Task.FromResult(false);
                    }

                    stored = candidate;
                    saved = candidate;
                    etag = "saved";
                    _saveOrder.Add("parent");
                    return Task.FromResult(true);
                }));

        // Act
        var result = await Service.RenameFilm(
            new CatalogueRenameCommand(film.Id.ToString(), newName), CancellationToken.None);

        // Assert
        result.Status.Should().Be(CatalogueRenameStatus.Ok);
        saved.Should().NotBeNull();
        saved!.Name.Should().Be(newName);
        saved.Trailers.Should().ContainSingle().Which.Id.Should().Be(trailer.Id);
        _mocker.GetMock<IFilmRepository>().Verify(r => r.Save(It.IsAny<Film>()), Times.Never);
    }

    [Fact(DisplayName =
        "Renaming a TV show keeps a trailer attached while the rename is in flight, because the show is re-read and replaced with its ETag and the episode row for that trailer is already deleted.")]
    public async Task tv_show_rename_keeps_a_trailer_attached_concurrently()
    {
        // Arrange
        var show = AddShow("Synthetic Drama");
        AddEpisode(show);
        var trailer = new TvShowTrailer
        {
            Id = _fixture.CreateGuid(),
            Title = _fixture.CreateTitle(),
            Url = new Uri($"https://www.youtube.com/watch?v={_fixture.CreateYouTubeId()}"),
            Length = _fixture.CreateDuration()
        };
        var newName = "Synthetic Drama Restored";
        var stored = CopyShow(show);
        var etag = "first";
        TvShow? saved = null;
        _mocker.GetMock<ITvShowRepository>()
            .Setup(r => r.Update(show.Id, It.IsAny<Func<TvShow, bool>>()))
            .Returns<Guid, Func<TvShow, bool>>((id, mutate) => TvShowDocumentUpdate.Apply(
                id,
                mutate,
                _ => Task.FromResult<TvShowVersion?>(new TvShowVersion(CopyShow(stored), etag)),
                (candidate, match) =>
                {
                    if (match != etag)
                    {
                        return Task.FromResult(false);
                    }

                    if (stored.Trailers is not { Count: > 0 })
                    {
                        stored = CopyShow(stored);
                        stored.Trailers = [trailer];
                        etag = "attached";
                        return Task.FromResult(false);
                    }

                    stored = candidate;
                    saved = candidate;
                    etag = "saved";
                    _saveOrder.Add("parent");
                    return Task.FromResult(true);
                }));

        // Act
        var result = await Service.RenameTvShow(
            new CatalogueRenameCommand(show.Id.ToString(), newName), CancellationToken.None);

        // Assert
        result.Status.Should().Be(CatalogueRenameStatus.Ok);
        saved.Should().NotBeNull();
        saved!.Name.Should().Be(newName);
        saved.Trailers.Should().ContainSingle().Which.Id.Should().Be(trailer.Id);
        _mocker.GetMock<ITvShowRepository>().Verify(r => r.Save(It.IsAny<TvShow>()), Times.Never);
    }

    private static TvShow CopyShow(TvShow source)
    {
        var copy = new TvShow(source.Name) { Id = source.Id };
        if (source.Trailers is not null)
        {
            copy.Trailers = source.Trailers.Select(trailer => new TvShowTrailer
            {
                Id = trailer.Id,
                Title = trailer.Title,
                Url = trailer.Url,
                Length = trailer.Length
            }).ToList();
        }

        return copy;
    }

    private static Film CopyFilm(Film source)
    {
        var copy = new Film(source.Name) { Id = source.Id, OldTweeted = source.OldTweeted, TweetPost = source.TweetPost };
        if (source.Trailers is not null)
        {
            copy.Trailers = source.Trailers.Select(trailer => new FilmTrailer
            {
                Id = trailer.Id,
                Title = trailer.Title,
                Url = trailer.Url,
                Length = trailer.Length
            }).ToList();
        }

        return copy;
    }

    [Fact(DisplayName =
        "A new name already used by another entity of the same kind (any case) is a 409 with no redirect and no save, like the podcast rename.")]
    public async Task clash_is_conflict()
    {
        // Arrange
        var organisation = AddOrganisation();
        AddOrganisation(NewName.ToUpperInvariant());
        AddReport(organisation);

        // Act
        var result = await Service.RenameNewsOrganisation(
            new CatalogueRenameCommand(organisation.Id.ToString(), NewName), CancellationToken.None);

        // Assert
        result.Status.Should().Be(CatalogueRenameStatus.Conflict);
        result.AmbiguousIds.Should().BeNull();
        _redirects.Should().BeEmpty();
        _saveOrder.Should().BeEmpty();
        organisation.Name.Should().Be(OldName);
    }

    [Fact(DisplayName =
        "A name clash with a different kind is not a conflict: a TV show may take a news organisation's or a podcast's name.")]
    public async Task clash_is_per_kind()
    {
        // Arrange
        AddOrganisation(NewName);
        var show = AddShow(OldName);

        // Act
        var result = await Service.RenameTvShow(
            new CatalogueRenameCommand(show.Id.ToString(), NewName), CancellationToken.None);

        // Assert
        result.Status.Should().Be(CatalogueRenameStatus.Ok);
        show.Name.Should().Be(NewName);
    }

    [Fact(DisplayName =
        "An ambiguous name identifier is a 409 carrying the candidate ids (as the kind's GET does); an unknown one is a 404.")]
    public async Task ambiguous_and_missing_identifiers()
    {
        // Arrange
        var first = AddFilm("Synthetic Remake");
        var second = AddFilm("Synthetic Remake");

        // Act
        var ambiguous = await Service.RenameFilm(
            new CatalogueRenameCommand("Synthetic%20Remake", "Synthetic Remake 1999"), CancellationToken.None);
        var missing = await Service.RenameFilm(
            new CatalogueRenameCommand(_fixture.CreateGuid().ToString(), "Anything"), CancellationToken.None);

        // Assert
        ambiguous.Status.Should().Be(CatalogueRenameStatus.Conflict);
        ambiguous.AmbiguousIds.Should().BeEquivalentTo([first.Id, second.Id]);
        missing.Status.Should().Be(CatalogueRenameStatus.NotFound);
        _redirects.Should().BeEmpty();
        _saveOrder.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "Renaming one of two films that share a title by guid renames it but writes no redirect, because the old URL still belongs to the other film.")]
    public async Task homonym_keeps_old_url()
    {
        // Arrange
        var renamed = AddFilm("Synthetic Remake");
        var other = AddFilm("Synthetic Remake");

        // Act
        var result = await Service.RenameFilm(
            new CatalogueRenameCommand(renamed.Id.ToString(), "Synthetic Remake 1999"), CancellationToken.None);

        // Assert
        result.Status.Should().Be(CatalogueRenameStatus.Ok);
        renamed.Name.Should().Be("Synthetic Remake 1999");
        other.Name.Should().Be("Synthetic Remake");
        _redirects.Should().BeEmpty();
        _saveOrder.Should().Equal("parent");
    }

    [Theory(DisplayName =
        "A new name with '/' is InvalidName (500, like the podcast rename) and a blank one is BadRequest; neither changes anything.")]
    [InlineData("Synthetic/News", CatalogueRenameStatus.InvalidName)]
    [InlineData("   ", CatalogueRenameStatus.BadRequest)]
    public async Task invalid_names(string newName, CatalogueRenameStatus expected)
    {
        // Arrange
        var organisation = AddOrganisation();

        // Act
        var result = await Service.RenameNewsOrganisation(
            new CatalogueRenameCommand(organisation.Id.ToString(), newName), CancellationToken.None);

        // Assert
        result.Status.Should().Be(expected);
        _redirects.Should().BeEmpty();
        _saveOrder.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "When the redirect loop guard refuses, the result is BadRequest and nothing is saved, like the podcast rename.")]
    public async Task unsafe_redirect_is_bad_request()
    {
        // Arrange
        var show = AddShow(OldName);
        AddEpisode(show);
        _mocker.GetMock<IRedirectService>()
            .Setup(r => r.IsCatalogueRedirectSafe(It.IsAny<CatalogueRedirect>()))
            .ReturnsAsync(false);

        // Act
        var result = await Service.RenameTvShow(
            new CatalogueRenameCommand(show.Id.ToString(), NewName), CancellationToken.None);

        // Assert
        result.Status.Should().Be(CatalogueRenameStatus.BadRequest);
        show.Name.Should().Be(OldName);
        _saveOrder.Should().BeEmpty();
        _merges.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "If saving the children fails neither the redirect nor the parent is written, and retrying the same request " +
        "finishes the rename, saving only the children that are still stale, then the redirect, then the parent.")]
    public async Task retry_after_partial_failure()
    {
        // Arrange
        var organisation = AddOrganisation();
        var reports = Enumerable.Range(0, 3).Select(_ => AddReport(organisation)).ToArray();
        var repository = _mocker.GetMock<INewsReportRepository>();
        repository.Setup(r => r.Save(It.IsAny<IEnumerable<NewsReport>>()))
            .ThrowsAsync(new InvalidOperationException("synthetic Cosmos failure"));

        // Act
        var first = await Service.RenameNewsOrganisation(
            new CatalogueRenameCommand(organisation.Id.ToString(), NewName), CancellationToken.None);
        var parentSavedAfterFailure = _saveOrder.Contains("parent");
        var redirectsAfterFailure = _redirects.Count;
        // The in-memory reports kept the new name, as if two saved before the failure; one is still stale.
        reports[2].NewsOrganisationName = OldName;
        organisation.Name = OldName;
        repository.Setup(r => r.Save(It.IsAny<IEnumerable<NewsReport>>()))
            .Callback<IEnumerable<NewsReport>>(batch => _saveOrder.Add($"children:{batch.Count()}"))
            .Returns(Task.CompletedTask);
        _saveOrder.Clear();
        var retry = await Service.RenameNewsOrganisation(
            new CatalogueRenameCommand(organisation.Id.ToString(), NewName), CancellationToken.None);

        // Assert
        first.Status.Should().Be(CatalogueRenameStatus.Failed);
        parentSavedAfterFailure.Should().BeFalse();
        redirectsAfterFailure.Should().Be(0);
        retry.Status.Should().Be(CatalogueRenameStatus.Ok);
        _saveOrder.Should().Equal("children:1", "redirect", "parent");
        reports.Should().OnlyContain(r => r.NewsOrganisationName == NewName);
        _redirects.Should().ContainSingle().Which.Should().Match<CatalogueRedirect>(r => r.Key == $"news/{OldName}" && r.NewName == NewName);
    }

    [Fact(DisplayName =
        "Repeating a completed rename by guid is idempotent: no new redirect, no parent save, unchanged children not " +
        "rewritten, and the search patch re-runs.")]
    public async Task repeat_is_idempotent()
    {
        // Arrange
        var show = AddShow(NewName);
        var episode = AddEpisode(show);

        // Act
        var result = await Service.RenameTvShow(
            new CatalogueRenameCommand(show.Id.ToString(), NewName), CancellationToken.None);

        // Assert
        result.Status.Should().Be(CatalogueRenameStatus.Ok);
        _redirects.Should().BeEmpty();
        _saveOrder.Should().BeEmpty();
        _merges.Single().Keys.Should().Equal(episode.Id.ToString());
    }

    [Fact(DisplayName =
        "A search document that is not indexed (404, e.g. a removed child) is skipped; any other per-document failure reports Failure.")]
    public async Task search_patch_outcomes()
    {
        // Arrange
        var organisation = AddOrganisation();
        var notIndexed = AddReport(organisation, removed: true);
        var failing = AddReport(organisation);
        _mergeStatus[notIndexed.Id.ToString()] = 404;

        // Act
        var skipped = await Service.RenameNewsOrganisation(
            new CatalogueRenameCommand(organisation.Id.ToString(), NewName), CancellationToken.None);
        _mergeStatus[failing.Id.ToString()] = 503;
        var failed = await Service.RenameNewsOrganisation(
            new CatalogueRenameCommand(organisation.Id.ToString(), NewName), CancellationToken.None);

        // Assert
        skipped.Status.Should().Be(CatalogueRenameStatus.Ok);
        skipped.SearchIndexer!.IndexerState.Should().Be(IndexerState.Executed);
        failed.Status.Should().Be(CatalogueRenameStatus.Ok);
        failed.SearchIndexer!.IndexerState.Should().Be(IndexerState.Failure);
    }

    [Fact(DisplayName =
        "A news organisation with no reports still renames; the search state is NoDocuments, as IndexEpisodes reports for none.")]
    public async Task no_children()
    {
        // Arrange
        var organisation = AddOrganisation();

        // Act
        var result = await Service.RenameNewsOrganisation(
            new CatalogueRenameCommand(organisation.Id.ToString(), NewName), CancellationToken.None);

        // Assert
        result.Status.Should().Be(CatalogueRenameStatus.Ok);
        result.SearchIndexer!.EpisodeIndexRequestState.Should().Be(EpisodeIndexRequestState.NoDocuments);
        _merges.Should().BeEmpty();
    }

    [Fact(DisplayName = "Search patches go in batches of at most 1000 documents (the Azure Search limit).")]
    public async Task search_patch_batches()
    {
        // Arrange
        var show = AddShow(OldName);
        for (var i = 0; i < PlayableSearchRename.MergeBatchSize + 5; i++)
        {
            AddEpisode(show);
        }

        // Act
        var result = await Service.RenameTvShow(
            new CatalogueRenameCommand(show.Id.ToString(), NewName), CancellationToken.None);

        // Assert
        result.Status.Should().Be(CatalogueRenameStatus.Ok);
        _merges.Select(m => m.Keys.Length).Should().Equal(PlayableSearchRename.MergeBatchSize, 5);
    }

    [Fact(DisplayName =
        "Renaming a news organisation to a Korean-only name keeps its existing usable fileKey, because renames never re-key a valid key.")]
    public async Task news_organisation_rename_to_non_latin_keeps_key()
    {
        // Arrange
        var organisation = AddOrganisation();
        var fileKey = organisation.FileKey;

        // Act
        var result = await Service.RenameNewsOrganisation(
            new CatalogueRenameCommand(organisation.Id.ToString(), "오늘의 뉴스"), CancellationToken.None);

        // Assert
        result.Status.Should().Be(CatalogueRenameStatus.Ok);
        organisation.Name.Should().Be("오늘의 뉴스");
        organisation.FileKey.Should().Be(fileKey);
    }

    [Theory(DisplayName =
        "Renaming a TV show whose stored fileKey is unusable (empty, prefix-only, underscore-only or prefix plus _N) repairs it to a usable unique key, so the next publish is not refused.")]
    [InlineData("")]
    [InlineData("tvshow-")]
    [InlineData("tvshow-_")]
    [InlineData("tvshow-_12")]
    public async Task tv_show_rename_repairs_unusable_key(string brokenKey)
    {
        // Arrange
        var show = new TvShow(OldName) { Id = _fixture.CreateGuid() };
        show.FileKey = brokenKey;
        _shows.Add(show);

        // Act
        var result = await Service.RenameTvShow(
            new CatalogueRenameCommand(show.Id.ToString(), "주간 이야기"), CancellationToken.None);

        // Assert
        result.Status.Should().Be(CatalogueRenameStatus.Ok);
        show.FileKey.Should().Be(FileKeyFactory.TvShowPrefix + FileKeyFactory.GetIdSlug(show.Id));
    }

    [Theory(DisplayName =
        "Renaming a TV show whose stored fileKey has a one-letter slug (tvshow-x) keeps that key, to a Latin or a Korean name: a valid key is never re-keyed by a rename.")]
    [InlineData("Synthetic Renamed Show")]
    [InlineData("주간 이야기")]
    public async Task tv_show_rename_keeps_one_letter_key(string newName)
    {
        // Arrange
        var show = new TvShow(OldName) { Id = _fixture.CreateGuid() };
        show.FileKey = FileKeyFactory.TvShowPrefix + "x";
        _shows.Add(show);

        // Act
        var result = await Service.RenameTvShow(
            new CatalogueRenameCommand(show.Id.ToString(), newName), CancellationToken.None);

        // Assert
        result.Status.Should().Be(CatalogueRenameStatus.Ok);
        show.FileKey.Should().Be(FileKeyFactory.TvShowPrefix + "x");
    }

    private NewsShow AddShowWithReport(NewsOrganisation organisation, string name, out NewsReport report)
    {
        var show = new NewsShow(name)
        {
            Id = _fixture.CreateGuid(),
            NewsOrganisationId = organisation.Id,
            NewsOrganisationName = organisation.Name
        };
        _newsShows.Add(show);
        report = AddReport(organisation);
        report.SetNewsShowProperties(show, organisation.Removed);
        return show;
    }

    [Fact(DisplayName =
        "Renaming a news show writes the redirect newsshow/{old} -> {new} (the bare new name, independent of the organisation), " +
        "renames newsShowName on that show's reports only and patches newsShowName (never seriesName, which is the organisation name) on exactly those reports' search documents, " +
        "saving the reports before the show.")]
    public async Task news_show_rename_redirects_and_cascades_to_its_reports()
    {
        // Arrange
        var organisation = AddOrganisation();
        var show = AddShowWithReport(organisation, "Synthetic Panorama", out var showReport);
        var otherShow = AddShowWithReport(organisation, "Synthetic Other Show", out var otherShowReport);
        var deskReport = AddReport(organisation);
        var otherOrganisation = AddOrganisation("Synthetic Other Desk");
        var foreignReport = AddReport(otherOrganisation);

        // Act
        var result = await Service.RenameNewsShow(
            new CatalogueRenameCommand(show.Id.ToString(), $"  {NewName} "), CancellationToken.None);

        // Assert
        result.Status.Should().Be(CatalogueRenameStatus.Ok);
        _redirects.Should().ContainSingle();
        _redirects[0].Key.Should().Be("newsshow/Synthetic Panorama");
        _redirects[0].NewName.Should().Be(NewName);
        show.Name.Should().Be(NewName);
        showReport.NewsShowName.Should().Be(NewName);
        showReport.NewsShowId.Should().Be(show.Id);
        otherShowReport.NewsShowName.Should().Be(otherShow.Name);
        deskReport.NewsShowName.Should().BeNull();
        foreignReport.NewsShowName.Should().BeNull();
        _saveOrder.Should().Equal("children:1", "redirect", "parent");
        _merges.Should().ContainSingle();
        _merges[0].Field.Should().Be("newsShowName");
        _merges[0].Value.Should().Be(NewName);
        _merges[0].Keys.Should().Equal(showReport.Id.ToString());
        _merges.Should().NotContain(m => m.Field == "seriesName");
    }

    [Fact(DisplayName =
        "Renaming a news show writes only its name and file key (one PatchRename), never a full Save, because a Save would " +
        "overwrite the indexer's latestReleased / lastIndexed / indexing written since the rename read the show.")]
    public async Task news_show_rename_patches_only_name_and_file_key()
    {
        // Arrange
        var organisation = AddOrganisation();
        var show = AddShowWithReport(organisation, "Synthetic Panorama", out _);
        var originalFileKey = show.FileKey;

        // Act
        var result = await Service.RenameNewsShow(
            new CatalogueRenameCommand(show.Id.ToString(), NewName), CancellationToken.None);

        // Assert
        result.Status.Should().Be(CatalogueRenameStatus.Ok);
        _newsShowRenamePatches.Should().ContainSingle()
            .Which.Should().Be((show.Id, NewName, originalFileKey));
        _mocker.GetMock<INewsShowRepository>().Verify(r => r.Save(It.IsAny<NewsShow>()), Times.Never);
    }

    [Fact(DisplayName =
        "Renaming a news show to a name another news show has, in any case, is a 409 with no redirect, no save and no search patch, " +
        "because news show names are unique across organisations.")]
    public async Task news_show_rename_to_existing_name_is_conflict()
    {
        // Arrange
        var organisation = AddOrganisation();
        var show = AddShowWithReport(organisation, "Synthetic Panorama", out var report);
        var otherOrganisation = AddOrganisation("Synthetic Other Desk");
        AddShowWithReport(otherOrganisation, NewName.ToUpperInvariant(), out _);

        // Act
        var result = await Service.RenameNewsShow(
            new CatalogueRenameCommand(show.Id.ToString(), NewName), CancellationToken.None);

        // Assert
        result.Status.Should().Be(CatalogueRenameStatus.Conflict);
        _redirects.Should().BeEmpty();
        _saveOrder.Should().BeEmpty();
        _merges.Should().BeEmpty();
        show.Name.Should().Be("Synthetic Panorama");
        report.NewsShowName.Should().Be("Synthetic Panorama");
    }

    [Fact(DisplayName =
        "Renaming an unknown news show is a 404 with nothing written.")]
    public async Task news_show_rename_unknown_is_not_found()
    {
        // Arrange
        // Act
        var byId = await Service.RenameNewsShow(
            new CatalogueRenameCommand(_fixture.CreateGuid().ToString(), NewName), CancellationToken.None);
        var byName = await Service.RenameNewsShow(
            new CatalogueRenameCommand("Synthetic%20Missing", NewName), CancellationToken.None);

        // Assert
        byId.Status.Should().Be(CatalogueRenameStatus.NotFound);
        byName.Status.Should().Be(CatalogueRenameStatus.NotFound);
        _redirects.Should().BeEmpty();
        _saveOrder.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "A news show name containing '/' is refused (InvalidName) and nothing is written, because the redirect key newsshow/{old} " +
        "and the site path /news/{org}/{show} treat '/' as a separator.")]
    public async Task news_show_rename_with_slash_is_refused()
    {
        // Arrange
        var organisation = AddOrganisation();
        var show = AddShowWithReport(organisation, "Synthetic Panorama", out _);

        // Act
        var result = await Service.RenameNewsShow(
            new CatalogueRenameCommand(show.Id.ToString(), "Synthetic/Night"), CancellationToken.None);

        // Assert
        result.Status.Should().Be(CatalogueRenameStatus.InvalidName);
        _redirects.Should().BeEmpty();
        _saveOrder.Should().BeEmpty();
        show.Name.Should().Be("Synthetic Panorama");
    }

    [Fact(DisplayName =
        "Renaming a news show back to a name that is already a newsshow redirect source is refused (BadRequest) and changes nothing, " +
        "the same loop guard as every other kind: the stale newsshow/{name} key must be removed first.")]
    public async Task news_show_rename_back_is_refused_by_the_loop_guard()
    {
        // Arrange
        var organisation = AddOrganisation();
        var show = AddShowWithReport(organisation, "Synthetic Panorama", out var report);
        _mocker.GetMock<IRedirectService>()
            .Setup(r => r.IsCatalogueRedirectSafe(It.IsAny<CatalogueRedirect>()))
            .ReturnsAsync((CatalogueRedirect redirect) => !_redirects.Any(existing =>
                string.Equals(existing.Key, redirect.NewKey, StringComparison.OrdinalIgnoreCase)));
        var forward = await Service.RenameNewsShow(
            new CatalogueRenameCommand(show.Id.ToString(), NewName), CancellationToken.None);
        _saveOrder.Clear();

        // Act
        var back = await Service.RenameNewsShow(
            new CatalogueRenameCommand(show.Id.ToString(), "Synthetic Panorama"), CancellationToken.None);

        // Assert
        forward.Status.Should().Be(CatalogueRenameStatus.Ok);
        back.Status.Should().Be(CatalogueRenameStatus.BadRequest);
        _redirects.Should().ContainSingle().Which.Key.Should().Be("newsshow/Synthetic Panorama");
        _saveOrder.Should().BeEmpty();
        show.Name.Should().Be(NewName);
        report.NewsShowName.Should().Be(NewName);
    }

    [Fact(DisplayName =
        "A retry of a news show rename after the show was saved writes no second redirect and no second patch of the show, " +
        "and still re-runs the search update, because the new name is already in place.")]
    public async Task news_show_rename_retry_is_idempotent()
    {
        // Arrange
        var organisation = AddOrganisation();
        var show = AddShowWithReport(organisation, "Synthetic Panorama", out var report);
        var command = new CatalogueRenameCommand(show.Id.ToString(), NewName);
        await Service.RenameNewsShow(command, CancellationToken.None);

        // Act
        var retry = await Service.RenameNewsShow(command, CancellationToken.None);

        // Assert
        retry.Status.Should().Be(CatalogueRenameStatus.Ok);
        _redirects.Should().ContainSingle();
        _newsShowRenamePatches.Should().ContainSingle();
        report.NewsShowName.Should().Be(NewName);
        _merges.Should().HaveCount(2);
    }
}
