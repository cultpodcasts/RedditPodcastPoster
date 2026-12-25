using System.Linq.Expressions;
using System.Net;
using System.Text.Json;
using Api.Dtos;
using Api.Handlers;
using Api.Handlers.EliminationTerms;
using Api.Models;
using Api.Services.EliminationTerms;
using Api.Services.Episodes;
using Azure;
using Azure.Search.Documents;
using Azure.Search.Documents.Models;
using Microsoft.Azure.Functions.Worker.Http;
using FluentAssertions;
using FunctionHost.Tests.Api;
using FunctionHost.Tests.Api.Services;
using Microsoft.Azure.Cosmos;
using Microsoft.Azure.Cosmos.Linq;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.News;
using RedditPodcastPoster.Models.TvShows;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.Persistence.Providers;
using Xunit;
using EliminationTermsDocument = RedditPodcastPoster.Models.Subjects.EliminationTerms;

namespace FunctionHost.Tests.BusinessRules.EliminationTerms;

/// <summary>
/// RPP #2072 (Jon, 25 Dec): adding a term can apply it retroactively; unticked, it applies only within the index
/// period, as before.
/// </summary>
public class EliminationTermRetroactiveRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private readonly string _term;
    private readonly List<Episode> _episodes = [];
    private readonly List<TvShowEpisode> _tvShowEpisodes = [];
    private readonly List<NewsReport> _newsReports = [];
    private readonly List<string> _writes = [];
    private readonly List<string> _deletedFromSearch = [];
    private bool _searchDeleteSucceeds = true;

    public EliminationTermRetroactiveRules()
    {
        _term = $"term {_fixture.CreateGuid():N}";
        _mocker.GetMock<IEliminationTermsRepository>()
            .Setup(r => r.Get())
            .ReturnsAsync(() => new EliminationTermsDocument { Terms = [_term] });

        var episodes = _mocker.GetMock<IEpisodeRepository>();
        episodes.Setup(r => r.GetAllBy(It.IsAny<Expression<Func<Episode, bool>>>()))
            .Returns((Expression<Func<Episode, bool>> x) => Stream(_episodes.Where(x.Compile())));
        episodes.Setup(r => r.Save(It.IsAny<IEnumerable<Episode>>()))
            .Callback((IEnumerable<Episode> x) => _writes.AddRange(x.Select(e => $"save {e.Id}")))
            .Returns(Task.CompletedTask);
        episodes.Setup(r => r.GetEpisode(It.IsAny<Guid>(), It.IsAny<Guid>()))
            .ReturnsAsync((Guid _, Guid id) => _episodes.SingleOrDefault(x => x.Id == id));
        var tvShowEpisodes = _mocker.GetMock<ITvShowEpisodeRepository>();
        tvShowEpisodes.Setup(r => r.GetTvShowEpisode(It.IsAny<Guid>(), It.IsAny<Guid>()))
            .ReturnsAsync((Guid _, Guid id) => _tvShowEpisodes.SingleOrDefault(x => x.Id == id));
        tvShowEpisodes.Setup(r => r.GetAllBy(It.IsAny<Expression<Func<TvShowEpisode, bool>>>()))
            .Returns((Expression<Func<TvShowEpisode, bool>> x) => Stream(_tvShowEpisodes.Where(x.Compile())));
        tvShowEpisodes.Setup(r => r.Save(It.IsAny<IEnumerable<TvShowEpisode>>()))
            .Callback((IEnumerable<TvShowEpisode> x) => _writes.AddRange(x.Select(e => $"save {e.Id}")))
            .Returns(Task.CompletedTask);
        var newsReports = _mocker.GetMock<INewsReportRepository>();
        newsReports.Setup(r => r.GetNewsReport(It.IsAny<Guid>(), It.IsAny<Guid>()))
            .ReturnsAsync((Guid _, Guid id) => _newsReports.SingleOrDefault(x => x.Id == id));
        newsReports.Setup(r => r.GetAllBy(It.IsAny<Expression<Func<NewsReport, bool>>>()))
            .Returns((Expression<Func<NewsReport, bool>> x) => Stream(_newsReports.Where(x.Compile())));
        newsReports.Setup(r => r.Save(It.IsAny<IEnumerable<NewsReport>>()))
            .Callback((IEnumerable<NewsReport> x) => _writes.AddRange(x.Select(e => $"save {e.Id}")))
            .Returns(Task.CompletedTask);

        episodes.Setup(r => r.GetAllBy(
                It.IsAny<Expression<Func<Episode, bool>>>(),
                It.IsAny<Expression<Func<Episode, EliminationTermMatch>>>()))
            .Returns((Expression<Func<Episode, bool>> x, Expression<Func<Episode, EliminationTermMatch>> p) =>
                Stream(_episodes.Where(x.Compile()).Select(p.Compile())));
        tvShowEpisodes.Setup(r => r.GetAllBy(
                It.IsAny<Expression<Func<TvShowEpisode, bool>>>(),
                It.IsAny<Expression<Func<TvShowEpisode, EliminationTermMatch>>>()))
            .Returns((Expression<Func<TvShowEpisode, bool>> x, Expression<Func<TvShowEpisode, EliminationTermMatch>> p) =>
                Stream(_tvShowEpisodes.Where(x.Compile()).Select(p.Compile())));
        newsReports.Setup(r => r.GetAllBy(
                It.IsAny<Expression<Func<NewsReport, bool>>>(),
                It.IsAny<Expression<Func<NewsReport, EliminationTermMatch>>>()))
            .Returns((Expression<Func<NewsReport, bool>> x, Expression<Func<NewsReport, EliminationTermMatch>> p) =>
                Stream(_newsReports.Where(x.Compile()).Select(p.Compile())));

        var search = new SearchCleanupMock();
        search.Client
            .Setup(c => c.DeleteDocumentsAsync(
                "id", It.IsAny<IEnumerable<string>>(), It.IsAny<IndexDocumentsOptions>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string _, IEnumerable<string> ids, IndexDocumentsOptions _, CancellationToken _) =>
            {
                var keys = ids.ToArray();
                _deletedFromSearch.AddRange(keys);
                _writes.AddRange(keys.Select(x => $"search {x}"));
                var results = keys.Select(x => SearchModelFactory.IndexingResult(
                    x, null, _searchDeleteSucceeds, _searchDeleteSucceeds ? 200 : 503));
                return Response.FromValue(SearchModelFactory.IndexDocumentsResult(results), Mock.Of<Response>());
            });
        _mocker.Use(search.Cleanup);
    }

    private static async IAsyncEnumerable<T> Stream<T>(IEnumerable<T> items)
    {
        var matches = items.ToArray();
        await Task.Yield();
        foreach (var item in matches)
        {
            yield return item;
        }
    }

    private Episode Episode(string title, string description) =>
        new() { Id = _fixture.CreateGuid(), PodcastId = _fixture.CreateGuid(), Title = title, Description = description };

    private Task<EliminationTermSweepCounts?> Sweep() =>
        _mocker.CreateInstance<EliminationTermSweep>().Sweep(_term, CancellationToken.None);

    [Fact(DisplayName =
        "A retroactive sweep marks removed every stored episode, TV episode and news report whose title or " +
        "description contains the term, whatever its case or age, and reports how many of each (#2072).")]
    public async Task matches_are_removed_and_counted()
    {
        // Arrange
        var inTitle = Episode($"A {_term.ToUpperInvariant()} b", _fixture.CreateTitle());
        var inDescription = Episode(_fixture.CreateTitle(), $"x {_term} y");
        var other = Episode(_fixture.CreateTitle(), _fixture.CreateTitle());
        _episodes.AddRange([inTitle, inDescription, other]);
        var tvShowEpisode = new TvShowEpisode { Id = _fixture.CreateGuid(), Title = _term };
        _tvShowEpisodes.Add(tvShowEpisode);
        var report = new NewsReport { Id = _fixture.CreateGuid(), Title = _fixture.CreateTitle(), Description = _term };
        _newsReports.Add(report);

        // Act
        var counts = await Sweep();

        // Assert
        counts.Should().Be(new EliminationTermSweepCounts(2, 1, 1));
        new[] { inTitle.Removed, inDescription.Removed, tvShowEpisode.Removed, report.Removed }.Should().OnlyContain(x => x);
        other.Removed.Should().BeFalse();
    }

    [Fact(DisplayName =
        "A swept item is deleted from search before it is saved as removed, because search does not soft-delete (#2072).")]
    public async Task search_documents_are_deleted_first()
    {
        // Arrange
        var episode = Episode(_term, _fixture.CreateTitle());
        _episodes.Add(episode);

        // Act
        await Sweep();

        // Assert
        _writes.Should().Equal($"search {episode.Id}", $"save {episode.Id}");
    }

    [Fact(DisplayName =
        "When the search delete fails, the sweep fails and saves nothing in that batch, so a retry finds the items " +
        "again (#2072).")]
    public async Task failed_search_delete_saves_nothing()
    {
        // Arrange
        _searchDeleteSucceeds = false;
        var episode = Episode(_term, _fixture.CreateTitle());
        _episodes.Add(episode);

        // Act
        var act = Sweep;

        // Assert
        await act.Should().ThrowAsync<InvalidOperationException>();
        _writes.Should().NotContain($"save {episode.Id}");
    }

    [Fact(DisplayName = "An item already removed is left alone by a sweep, so running it again changes nothing (#2072).")]
    public async Task removed_items_are_skipped()
    {
        // Arrange
        var episode = Episode(_term, _fixture.CreateTitle());
        episode.Removed = true;
        _episodes.Add(episode);

        // Act
        var counts = await Sweep();

        // Assert
        counts.Should().Be(new EliminationTermSweepCounts(0, 0, 0));
        _writes.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "A term deleted again before its queued sweep runs is not applied, because the admin withdrew it (#2072).")]
    public async Task withdrawn_term_is_not_applied()
    {
        // Arrange
        _mocker.GetMock<IEliminationTermsRepository>()
            .Setup(r => r.Get())
            .ReturnsAsync(new EliminationTermsDocument { Terms = [] });
        _episodes.Add(Episode(_term, _fixture.CreateTitle()));

        // Act
        var counts = await Sweep();

        // Assert
        counts.Should().BeNull();
        _writes.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "The sweep's Cosmos query matches the lower-cased title or description, so the database finds what the index " +
        "pass would (#2072).")]
    public async Task query_lower_cases_title_and_description()
    {
        // Arrange
        Expression<Func<Episode, bool>>? selector = null;
        _mocker.GetMock<IEpisodeRepository>()
            .Setup(r => r.GetAllBy(It.IsAny<Expression<Func<Episode, bool>>>()))
            .Returns((Expression<Func<Episode, bool>> x) =>
            {
                selector = x;
                return Stream(Array.Empty<Episode>());
            });
        await Sweep();
        using var client = CreateClient();

        // Act
        var query = client.GetContainer("db", "episodes").GetItemLinqQueryable<Episode>()
            .Where(selector!).ToQueryDefinition().QueryText;

        // Assert
        query.Should().Contain("LOWER(root[\"title\"])").And.Contain("LOWER(root[\"description\"])");
    }

    private async Task<HttpResponseData> GetMatches(string term)
    {
        _mocker.Use<IEliminationTermSweep>(_mocker.CreateInstance<EliminationTermSweep>());
        var context = new HandlerContext(HttpTestHelpers.CreateRequestResponse("GET").Item1.Object, null);
        return await _mocker.CreateInstance<GetEliminationTermMatchesHandler>()
            .Handle(context, term, CancellationToken.None);
    }

    [Fact(DisplayName =
        "The match count for a term, listed or not, says per kind how many items a retroactive add would mark " +
        "removed: the stored form of the term, items already removed left out, and nothing changed (#2120).")]
    public async Task matches_count_what_the_sweep_would_remove()
    {
        // Arrange
        _mocker.GetMock<IEliminationTermsRepository>()
            .Setup(r => r.Get())
            .ReturnsAsync(new EliminationTermsDocument { Terms = [] });
        var removed = Episode(_term, _fixture.CreateTitle());
        removed.Removed = true;
        _episodes.AddRange([
            Episode($"a {_term.ToUpperInvariant()}", _fixture.CreateTitle()),
            Episode(_fixture.CreateTitle(), _term),
            Episode(_fixture.CreateTitle(), _fixture.CreateTitle()),
            removed
        ]);
        _tvShowEpisodes.Add(new TvShowEpisode { Id = _fixture.CreateGuid(), Title = _term });

        // Act
        var response = await GetMatches($"  {_term.ToUpperInvariant()} ");

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Body.Position = 0;
        using var body = await JsonDocument.ParseAsync(response.Body);
        body.RootElement.GetProperty("term").GetString().Should().Be(_term);
        body.RootElement.GetProperty("episodes").GetInt32().Should().Be(2);
        body.RootElement.GetProperty("tvShowEpisodes").GetInt32().Should().Be(1);
        body.RootElement.GetProperty("newsReports").GetInt32().Should().Be(0);
        _writes.Should().BeEmpty();
        _episodes.Count(x => x.Removed).Should().Be(1);
    }

    [Theory(DisplayName =
        "A term that could not be added is not counted: the match count answers 400 and reads nothing (#2120).")]
    [InlineData("")]
    [InlineData("ab")]
    [InlineData("a/bc")]
    public async Task unaddable_term_is_not_counted(string term)
    {
        // Arrange
        _episodes.Add(Episode(term, term));

        // Act
        var response = await GetMatches(term);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        _mocker.GetMock<IEpisodeRepository>().Invocations.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "The match count's Cosmos query filters on lower-cased title and description and reads only the removed " +
        "flag, because it scans every stored item (#2120).")]
    public async Task count_query_projects_only_the_removed_flag()
    {
        // Arrange
        Expression<Func<Episode, bool>>? selector = null;
        Expression<Func<Episode, EliminationTermMatch>>? projection = null;
        _mocker.GetMock<IEpisodeRepository>()
            .Setup(r => r.GetAllBy(
                It.IsAny<Expression<Func<Episode, bool>>>(),
                It.IsAny<Expression<Func<Episode, EliminationTermMatch>>>()))
            .Returns((Expression<Func<Episode, bool>> x, Expression<Func<Episode, EliminationTermMatch>> p) =>
            {
                (selector, projection) = (x, p);
                return Stream(Array.Empty<EliminationTermMatch>());
            });
        await GetMatches(_term);
        using var client = CreateClient();

        // Act
        var query = client.GetContainer("db", "episodes").GetItemLinqQueryable<Episode>()
            .Where(selector!).Select(projection!).ToQueryDefinition().QueryText;

        // Assert
        query.Should().Contain("LOWER(root[\"title\"])").And.Contain("LOWER(root[\"description\"])")
            .And.Contain("\"removed\": root[\"removed\"]");
    }

    private CosmosClient CreateClient() =>
        new(
            "https://synthetic.documents.example:443/",
            Convert.ToBase64String(_fixture.CreateGuid().ToByteArray()),
            new CosmosClientOptions
            {
                UseSystemTextJsonSerializerWithOptions = new JsonSerializerOptionsProvider().GetJsonSerializerOptions()
            });

    private async Task<HttpResponseStatus> Post(bool? applyRetroactively, EliminationTermsChangeResult change)
    {
        _mocker.GetMock<IEliminationTermsRepository>()
            .Setup(r => r.Change(
                It.IsAny<Func<IReadOnlyList<string>, EliminationTermsChange>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(change);
        var context = new HandlerContext(HttpTestHelpers.CreateRequestResponse("POST").Item1.Object, null);
        var response = await _mocker.CreateInstance<PostEliminationTermHandler>().Handle(
            context,
            new AddEliminationTermRequest { Term = $"  {_term.ToUpperInvariant()} ", ApplyRetroactively = applyRetroactively },
            CancellationToken.None);
        return new HttpResponseStatus(response.StatusCode);
    }

    private sealed record HttpResponseStatus(HttpStatusCode Code);

    private void VerifyQueued(Times times) =>
        _mocker.GetMock<IEliminationTermSweepQueue>().Verify(q => q.EnqueueAsync(
            It.Is<EliminationTermSweepQueueMessage>(m => m.Term == _term), It.IsAny<CancellationToken>()), times);

    [Theory(DisplayName =
        "Adding a term with applyRetroactively queues one sweep for the stored form of the term, also when the term " +
        "was already listed (#2072).")]
    [InlineData(EliminationTermsChangeStatus.Committed)]
    [InlineData(EliminationTermsChangeStatus.Unchanged)]
    public async Task ticked_add_queues_a_sweep(EliminationTermsChangeStatus status)
    {
        // Arrange
        var change = new EliminationTermsChangeResult(status);

        // Act
        var response = await Post(true, change);

        // Assert
        response.Code.Should().Be(HttpStatusCode.Accepted);
        VerifyQueued(Times.Once());
    }

    [Theory(DisplayName =
        "Adding a term without applyRetroactively queues no sweep: it applies only within the index period (#2072).")]
    [InlineData(null)]
    [InlineData(false)]
    public async Task unticked_add_queues_nothing(bool? applyRetroactively)
    {
        // Arrange
        var change = new EliminationTermsChangeResult(EliminationTermsChangeStatus.Committed);

        // Act
        await Post(applyRetroactively, change);

        // Assert
        VerifyQueued(Times.Never());
    }

    [Theory(DisplayName = "A term that was not saved is never swept (#2072).")]
    [InlineData(EliminationTermsChangeStatus.Rejected)]
    [InlineData(EliminationTermsChangeStatus.Conflict)]
    public async Task unsaved_term_is_not_swept(EliminationTermsChangeStatus status)
    {
        // Arrange
        var change = new EliminationTermsChangeResult(status);

        // Act
        await Post(true, change);

        // Assert
        VerifyQueued(Times.Never());
    }

    [Fact(DisplayName =
        "When the sweep cannot be queued, the add answers 503 so the admin sends it again; the saved term is kept and " +
        "sending it again is safe (#2072).")]
    public async Task unqueued_sweep_is_retryable()
    {
        // Arrange
        _mocker.GetMock<IEliminationTermSweepQueue>()
            .Setup(q => q.EnqueueAsync(It.IsAny<EliminationTermSweepQueueMessage>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException(_fixture.CreateTitle()));

        // Act
        var response = await Post(true, new EliminationTermsChangeResult(EliminationTermsChangeStatus.Committed));

        // Assert
        response.Code.Should().Be(HttpStatusCode.ServiceUnavailable);
    }
}
