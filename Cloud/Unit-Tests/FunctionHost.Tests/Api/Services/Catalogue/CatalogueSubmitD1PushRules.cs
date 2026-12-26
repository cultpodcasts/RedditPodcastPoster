using System.Linq.Expressions;
using Api.Services.SubmitUrl;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.EntitySearchIndexer.D1Search;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.News;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.Search.Models;
using RedditPodcastPoster.UrlSubmission.Models;
using Xunit;

namespace FunctionHost.Tests.Api.Services.Catalogue;

public class CatalogueSubmitD1PushRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();

    [Fact(DisplayName =
        "A submitted news report is pushed to D1 from the stored item, because a D1 upsert replaces the row and the " +
        "submit only holds a partial copy (#2132).")]
    public async Task submitted_report_is_pushed_from_the_stored_item()
    {
        // Arrange
        var organisation = new NewsOrganisation(_fixture.CreateTitle()) { Id = _fixture.CreateGuid() };
        var report = new NewsReport(_fixture.CreateTitle()) { Id = _fixture.CreateGuid() };
        report.SetNewsOrganisationProperties(organisation);
        _mocker.GetMock<INewsReportRepository>()
            .Setup(r => r.GetBy(It.IsAny<Expression<Func<NewsReport, bool>>>()))
            .ReturnsAsync(report);
        var source = new CatalogueSearchSource(
            new Podcast { Id = organisation.Id, Name = organisation.Name },
            new Episode { Id = report.Id },
            CatalogueParentKind.NewsOrganisation);

        // Act
        await _mocker.CreateInstance<CatalogueSubmitD1Push>().PlayableAsync(source);

        // Assert
        _mocker.GetMock<ID1SearchSyncClient>().Verify(c => c.UpsertDocuments(
            It.Is<IReadOnlyCollection<D1SearchDocument>>(documents => documents.Any(d =>
                d.Id == report.Id.ToString() && d.Title == report.Title &&
                d.ContentKind == SearchContentKind.NewsReport)),
            It.IsAny<CancellationToken>()), Times.Once);
    }
}
