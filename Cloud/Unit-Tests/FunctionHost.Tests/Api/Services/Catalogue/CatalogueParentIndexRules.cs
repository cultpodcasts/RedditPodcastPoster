using System.Linq.Expressions;
using Api.Models;
using Api.Services.Catalogue;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Configuration.Options;
using RedditPodcastPoster.EntitySearchIndexer.Models;
using RedditPodcastPoster.EntitySearchIndexer.Services;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Models.News;
using RedditPodcastPoster.Models.TvShows;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.PodcastServices.Abstractions.Models;
using RedditPodcastPoster.PodcastServices.Abstractions.Updaters;
using RedditPodcastPoster.Search.Models;
using Xunit;

namespace FunctionHost.Tests.Api.Services.Catalogue;

public class CatalogueParentIndexRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private readonly SearchCleanupMock _search = new();
    private readonly List<TvShow> _shows = [];
    private readonly List<NewsOrganisation> _organisations = [];
    private readonly List<NewsShow> _newsShows = [];
    private readonly List<EpisodeSearchRecord> _uploaded = [];
    private readonly List<(Publisher Parent, IndexingContext Context)> _indexed = [];
    private CatalogueParentIndexResult _indexResult = new(CatalogueParentIndexStatus.Indexed);

    public CatalogueParentIndexRules()
    {
        _mocker.Use(NullLogger<CatalogueParentIndexService>.Instance);
        _mocker.Use(Options.Create(new IndexerOptions { ReleasedDaysAgo = 4 }));

        var tvShows = _mocker.GetMock<ITvShowRepository>();
        tvShows.Setup(x => x.GetTvShow(It.IsAny<Guid>()))
            .ReturnsAsync((Guid id) => _shows.SingleOrDefault(x => x.Id == id));
        tvShows.Setup(x => x.GetAllBy(It.IsAny<Expression<Func<TvShow, bool>>>()))
            .Returns((Expression<Func<TvShow, bool>> predicate) => _shows.Where(predicate.Compile()).ToAsyncEnumerable());

        var organisations = _mocker.GetMock<INewsOrganisationRepository>();
        organisations.Setup(x => x.GetNewsOrganisation(It.IsAny<Guid>()))
            .ReturnsAsync((Guid id) => _organisations.SingleOrDefault(x => x.Id == id));
        organisations.Setup(x => x.GetAllBy(It.IsAny<Expression<Func<NewsOrganisation, bool>>>()))
            .Returns((Expression<Func<NewsOrganisation, bool>> predicate) =>
                _organisations.Where(predicate.Compile()).ToAsyncEnumerable());

        var newsShows = _mocker.GetMock<INewsShowRepository>();
        newsShows.Setup(x => x.GetNewsShow(It.IsAny<Guid>()))
            .ReturnsAsync((Guid id) => _newsShows.SingleOrDefault(x => x.Id == id));
        newsShows.Setup(x => x.GetAllBy(It.IsAny<Expression<Func<NewsShow, bool>>>()))
            .Returns((Expression<Func<NewsShow, bool>> predicate) =>
                _newsShows.Where(predicate.Compile()).ToAsyncEnumerable());

        _mocker.GetMock<ICatalogueParentsUpdater>()
            .Setup(x => x.IndexParent(It.IsAny<Publisher>(), It.IsAny<IndexingContext>()))
            .Callback((Publisher parent, IndexingContext context) => _indexed.Add((parent, context)))
            .ReturnsAsync(() => _indexResult);

        _mocker.GetMock<IPlayableSearchDocumentSwap>()
            .Setup(s => s.UploadAsync(It.IsAny<IReadOnlyList<EpisodeSearchRecord>>(), It.IsAny<CancellationToken>()))
            .Callback<IReadOnlyList<EpisodeSearchRecord>, CancellationToken>((documents, _) => _uploaded.AddRange(documents))
            .ReturnsAsync(true);
        _mocker.Use(_search.Cleanup);
        _mocker.Use(NullLogger<CataloguePlayableSearchSync>.Instance);
        _mocker.Use(_mocker.CreateInstance<CataloguePlayableSearchSync>());
    }

    private CatalogueParentIndexService Sut => _mocker.CreateInstance<CatalogueParentIndexService>();

    private TvShow SeedTvShow(string? name = null)
    {
        var show = new TvShow(name ?? _fixture.CreateTitle()) { Id = _fixture.CreateGuid() };
        _shows.Add(show);
        return show;
    }

    private NewsOrganisation SeedOrganisation(string? name = null)
    {
        var organisation = new NewsOrganisation(name ?? _fixture.CreateTitle()) { Id = _fixture.CreateGuid() };
        _organisations.Add(organisation);
        return organisation;
    }

    private NewsReport ReportUnder(NewsOrganisation organisation)
    {
        var report = new NewsReport(_fixture.CreateTitle()) { Id = _fixture.CreateGuid(), Length = _fixture.CreateDuration() };
        report.SetNewsOrganisationProperties(organisation);
        return report;
    }

    private NewsShow SeedNewsShow(NewsOrganisation organisation, string? name = null)
    {
        var show = new NewsShow(name ?? _fixture.CreateTitle())
        {
            Id = _fixture.CreateGuid(),
            NewsOrganisationId = organisation.Id,
            NewsOrganisationName = organisation.Name
        };
        _newsShows.Add(show);
        return show;
    }

    private NewsReport ReportUnder(NewsOrganisation organisation, NewsShow show)
    {
        var report = new NewsReport(_fixture.CreateTitle()) { Id = _fixture.CreateGuid(), Length = _fixture.CreateDuration() };
        report.SetNewsOrganisationProperties(organisation);
        report.SetNewsShowProperties(show, organisation.Removed);
        return report;
    }

    [Fact(DisplayName =
        "A curator indexes a news organisation by its name (any case): the organisation it resolved is indexed, the saved " +
        "reports are pushed to search, and the result lists their ids, because the hub page links by name.")]
    public async Task index_by_name_indexes_and_pushes_to_search()
    {
        // Arrange
        var organisation = SeedOrganisation();
        var report = ReportUnder(organisation);
        _indexResult = new CatalogueParentIndexResult(CatalogueParentIndexStatus.Indexed, [report]);

        // Act
        var result = await Sut.IndexNewsOrganisation(organisation.Name.ToUpperInvariant(), CancellationToken.None);

        // Assert
        result.Status.Should().Be(CatalogueIndexStatus.Ok);
        result.IndexedIds.Should().Equal(report.Id);
        result.SearchIndexer!.IndexerState.Should().Be(IndexerState.Executed);
        _indexed.Should().ContainSingle().Which.Parent.Should().BeSameAs(organisation);
        _uploaded.Should().ContainSingle().Which.Id.Should().Be(report.Id.ToString());
    }

    [Fact(DisplayName =
        "A curator index runs with the same context as the podcast index: every resolver and expensive query on, " +
        "Spotify indexed, no podcast discovery, no YouTube indexing hints.")]
    public async Task index_uses_curator_context()
    {
        // Arrange
        var show = SeedTvShow();

        // Act
        await Sut.IndexTvShow(show.Id.ToString(), CancellationToken.None);

        // Assert
        var context = _indexed.Should().ContainSingle().Subject.Context;
        context.ReleasedSince.Should().NotBeNull();
        context.IndexSpotify.Should().BeTrue();
        context.SkipYouTubeUrlResolving.Should().BeFalse();
        context.SkipSpotifyUrlResolving.Should().BeFalse();
        context.SkipExpensiveYouTubeQueries.Should().BeFalse();
        context.SkipExpensiveSpotifyQueries.Should().BeFalse();
        context.SkipPodcastDiscovery.Should().BeTrue();
        context.UseYouTubeIndexingHints.Should().BeFalse();
    }

    [Fact(DisplayName =
        "An index that saved nothing is Ok with no ids and NoDocuments, because finding nothing new is not a failure.")]
    public async Task index_with_no_changes_is_ok()
    {
        // Arrange
        var show = SeedTvShow();
        _indexResult = new CatalogueParentIndexResult(CatalogueParentIndexStatus.Indexed, []);

        // Act
        var result = await Sut.IndexTvShow(show.Name, CancellationToken.None);

        // Assert
        result.Status.Should().Be(CatalogueIndexStatus.Ok);
        result.IndexedIds.Should().BeEmpty();
        result.SearchIndexer!.EpisodeIndexRequestState.Should().Be(EpisodeIndexRequestState.NoDocuments);
        _uploaded.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "An unknown name or id is NotFound and nothing is indexed, because the API answers 404.")]
    public async Task unknown_identifier_is_not_found()
    {
        // Arrange
        SeedTvShow();
        var unknownName = _fixture.CreateTitle();
        var unknownId = _fixture.CreateGuid().ToString();

        // Act
        var byName = await Sut.IndexTvShow(unknownName, CancellationToken.None);
        var byId = await Sut.IndexTvShow(unknownId, CancellationToken.None);

        // Assert
        byName.Status.Should().Be(CatalogueIndexStatus.NotFound);
        byId.Status.Should().Be(CatalogueIndexStatus.NotFound);
        _indexed.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "A TV show name is looked up among TV shows only, so a news organisation with that name is NotFound as a TV show.")]
    public async Task name_lookup_is_per_kind()
    {
        // Arrange
        var organisation = SeedOrganisation();

        // Act
        var result = await Sut.IndexTvShow(organisation.Name, CancellationToken.None);

        // Assert
        result.Status.Should().Be(CatalogueIndexStatus.NotFound);
        _indexed.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "A name shared by two TV shows is a Conflict with both ids and nothing is indexed, because the API answers 409 " +
        "like rename.")]
    public async Task ambiguous_name_is_conflict()
    {
        // Arrange
        var first = SeedTvShow();
        var second = SeedTvShow(first.Name);

        // Act
        var result = await Sut.IndexTvShow(first.Name, CancellationToken.None);

        // Assert
        result.Status.Should().Be(CatalogueIndexStatus.Conflict);
        result.AmbiguousIds.Should().BeEquivalentTo([first.Id, second.Id]);
        _indexed.Should().BeEmpty();
    }

    [Theory(DisplayName =
        "A refused, busy, or timed-out index maps to its status and nothing is pushed to search: NotIndexable, " +
        "SourcePodcastStillExists, AlreadyRunning (409), TimedOut (what was saved is not known at the cut), and " +
        "NothingToEnrich (an enrich-only pass that filled no link, #1400), and EnrichFailed (its lookups did not " +
        "finish, #1400), and NotFound (the parent was deleted before the indexing lease, #1402).")]
    [InlineData(CatalogueParentIndexStatus.NotIndexable, CatalogueIndexStatus.NotIndexable)]
    [InlineData(CatalogueParentIndexStatus.SourcePodcastStillExists, CatalogueIndexStatus.SourcePodcastStillExists)]
    [InlineData(CatalogueParentIndexStatus.TimedOut, CatalogueIndexStatus.TimedOut)]
    [InlineData(CatalogueParentIndexStatus.AlreadyRunning, CatalogueIndexStatus.AlreadyRunning)]
    [InlineData(CatalogueParentIndexStatus.NothingToEnrich, CatalogueIndexStatus.NothingToEnrich)]
    [InlineData(CatalogueParentIndexStatus.EnrichFailed, CatalogueIndexStatus.EnrichFailed)]
    [InlineData(CatalogueParentIndexStatus.NotFound, CatalogueIndexStatus.NotFound)]
    public async Task refused_index_maps_status(CatalogueParentIndexStatus indexStatus, CatalogueIndexStatus expected)
    {
        // Arrange
        var organisation = SeedOrganisation();
        _indexResult = new CatalogueParentIndexResult(indexStatus);

        // Act
        var result = await Sut.IndexNewsOrganisation(organisation.Name, CancellationToken.None);

        // Assert
        result.Status.Should().Be(expected);
        _uploaded.Should().BeEmpty();
    }

    [Theory(DisplayName =
        "When the parent is not indexable, the reason (Removed or NotAutoIndexed) is passed through, because the hub " +
        "page tells the curator why (#1400).")]
    [InlineData(CatalogueParentNotIndexableReason.Removed)]
    [InlineData(CatalogueParentNotIndexableReason.NotAutoIndexed)]
    public async Task not_indexable_passes_reason_through(CatalogueParentNotIndexableReason reason)
    {
        // Arrange
        var organisation = SeedOrganisation();
        _indexResult = new CatalogueParentIndexResult(CatalogueParentIndexStatus.NotIndexable, NotIndexableReason: reason);

        // Act
        var result = await Sut.IndexNewsOrganisation(organisation.Name, CancellationToken.None);

        // Assert
        result.Status.Should().Be(CatalogueIndexStatus.NotIndexable);
        result.NotIndexableReason.Should().Be(reason);
        _uploaded.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "When an enrich-only pass fills Spotify / Apple links on a news organisation that is not auto-indexed, the " +
        "result is Ok with EnrichOnly set and the enriched reports pushed to search, because the hub page reports " +
        "how many links were filled (#1400).")]
    public async Task enrich_only_index_is_ok_and_flags_enrich_only()
    {
        // Arrange
        var organisation = SeedOrganisation();
        var report = ReportUnder(organisation);
        _indexResult = new CatalogueParentIndexResult(CatalogueParentIndexStatus.Indexed, [report], EnrichOnly: true);

        // Act
        var result = await Sut.IndexNewsOrganisation(organisation.Name, CancellationToken.None);

        // Assert
        result.Status.Should().Be(CatalogueIndexStatus.Ok);
        result.EnrichOnly.Should().BeTrue();
        result.IndexedIds.Should().Equal(report.Id);
        _uploaded.Should().ContainSingle().Which.Id.Should().Be(report.Id.ToString());
    }

    [Fact(DisplayName =
        "When a TV show and a news organisation share an id (a moved parent that kept its id), then the news " +
        "organisation route indexes the news organisation it resolved, because the route's kind is the kind indexed.")]
    public async Task news_route_indexes_the_organisation_even_when_a_tv_show_shares_its_id()
    {
        // Arrange
        var organisation = SeedOrganisation();
        _shows.Add(new TvShow(_fixture.CreateTitle()) { Id = organisation.Id });

        // Act
        var result = await Sut.IndexNewsOrganisation(organisation.Id.ToString(), CancellationToken.None);

        // Assert
        result.Status.Should().Be(CatalogueIndexStatus.Ok);
        _indexed.Should().ContainSingle().Which.Parent.Should().BeSameAs(organisation);
    }

    [Fact(DisplayName =
        "An exception while indexing is Failed, not thrown, because the API answers 500 with an error body.")]
    public async Task exception_is_failed()
    {
        // Arrange
        var show = SeedTvShow();
        _mocker.GetMock<ICatalogueParentsUpdater>()
            .Setup(x => x.IndexParent(It.IsAny<Publisher>(), It.IsAny<IndexingContext>()))
            .ThrowsAsync(new InvalidOperationException(_fixture.CreateTitle()));

        // Act
        var result = await Sut.IndexTvShow(show.Name, CancellationToken.None);

        // Assert
        result.Status.Should().Be(CatalogueIndexStatus.Failed);
    }

    [Fact(DisplayName =
        "A curator indexes a NewsShow by name or id: the show is indexed, saved reports upload under the owning " +
        "organisation's seriesName, an ambiguous show name is Conflict, and NotIndexable(Removed) passes through (#1644).")]
    public async Task index_news_show_indexes_pushes_to_search_and_maps_refusals()
    {
        // Arrange
        var organisation = SeedOrganisation();
        var show = SeedNewsShow(organisation);
        var dupOne = SeedNewsShow(organisation, show.Name + " Dup");
        var dupTwo = SeedNewsShow(organisation, dupOne.Name);
        var report = ReportUnder(organisation, show);
        _indexResult = new CatalogueParentIndexResult(CatalogueParentIndexStatus.Indexed, [report]);

        // Act
        var byName = await Sut.IndexNewsShow(show.Name.ToLowerInvariant(), CancellationToken.None);
        var ambiguous = await Sut.IndexNewsShow(dupOne.Name, CancellationToken.None);
        _indexResult = new CatalogueParentIndexResult(
            CatalogueParentIndexStatus.NotIndexable,
            NotIndexableReason: CatalogueParentNotIndexableReason.Removed);
        var removed = await Sut.IndexNewsShow(show.Id.ToString(), CancellationToken.None);

        // Assert
        byName.Status.Should().Be(CatalogueIndexStatus.Ok);
        byName.IndexedIds.Should().Equal(report.Id);
        _indexed.Should().HaveCount(2);
        _indexed[0].Parent.Should().BeSameAs(show);
        _indexed[1].Parent.Should().BeSameAs(show);
        _uploaded.Should().ContainSingle().Which.SeriesName.Should().Be(organisation.Name);

        ambiguous.Status.Should().Be(CatalogueIndexStatus.Conflict);
        ambiguous.AmbiguousIds.Should().BeEquivalentTo([dupOne.Id, dupTwo.Id]);

        removed.Status.Should().Be(CatalogueIndexStatus.NotIndexable);
        removed.NotIndexableReason.Should().Be(CatalogueParentNotIndexableReason.Removed);
    }
}
