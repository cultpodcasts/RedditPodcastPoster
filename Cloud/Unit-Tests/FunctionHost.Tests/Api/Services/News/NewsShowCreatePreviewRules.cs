using System.Linq.Expressions;
using Api.Dtos;
using Api.Handlers;
using Api.Handlers.News;
using Api.Models;
using Api.Services.Catalogue;
using Api.Services.News;
using FluentAssertions;
using Microsoft.Azure.Functions.Worker.Http;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.CloudflareRedirect.Models;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.News;
using RedditPodcastPoster.Persistence.Abstractions.FileKeys;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using Xunit;

namespace FunctionHost.Tests.Api.Services.News;

/// <summary>cultpodcasts/Api#501: the look-only trial run of creating a news show.</summary>
public class NewsShowCreatePreviewRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private readonly List<NewsShow> _shows = [];
    private readonly NewsOrganisation _organisation;

    public NewsShowCreatePreviewRules()
    {
        _organisation = new NewsOrganisation(_fixture.CreateTitle()) { Id = _fixture.CreateGuid() };
        _mocker.GetMock<INewsOrganisationRepository>()
            .Setup(r => r.GetNewsOrganisation(_organisation.Id))
            .ReturnsAsync(_organisation);
        _mocker.GetMock<INewsShowRepository>()
            .Setup(r => r.GetAllBy(It.IsAny<Expression<Func<NewsShow, bool>>>()))
            .Returns((Expression<Func<NewsShow, bool>> selector) =>
                _shows.Where(selector.Compile()).ToAsyncEnumerable());
        _mocker.GetMock<ICatalogueNameRedirectGuard>()
            .Setup(g => g.Check(CatalogueRedirectKind.NewsShow, It.IsAny<string>()))
            .ReturnsAsync(new CatalogueNameRedirectCheck(CatalogueNameRedirectOutcome.Clear));
    }

    private NewsShowCreatePreviewService Sut() => _mocker.CreateInstance<NewsShowCreatePreviewService>();

    private NewsShowCreateCommand Command(string name) =>
        new() { Name = name, NewsOrganisationId = _organisation.Id };

    [Fact(DisplayName = "A trial create says the show would be created and writes nothing.")]
    public async Task nothing_is_written()
    {
        // Arrange
        var name = _fixture.CreateTitle();

        // Act
        var result = await Sut().PreviewAsync(Command(name), CancellationToken.None);

        // Assert
        result.Status.Should().Be(NewsShowCreateStatus.Accepted);
        result.NewsOrganisationName.Should().Be(_organisation.Name);
        _mocker.GetMock<INewsShowRepository>().Verify(r => r.Save(It.IsAny<NewsShow>()), Times.Never);
        _mocker.GetMock<IFileKeyAllocator>().VerifyNoOtherCalls();
        _mocker.GetMock<IParentIndexingLockStore>().VerifyNoOtherCalls();
    }

    [Fact(DisplayName = "A trial create refuses a taken name and a missing or removed organisation.")]
    public async Task refusals_match_the_write()
    {
        // Arrange
        var existing = new NewsShow(_fixture.CreateTitle()) { NewsOrganisationId = _organisation.Id };
        _shows.Add(existing);
        var sut = Sut();

        // Act
        var taken = await sut.PreviewAsync(Command(existing.Name), CancellationToken.None);
        var missing = await sut.PreviewAsync(
            new NewsShowCreateCommand { Name = _fixture.CreateTitle(), NewsOrganisationId = _fixture.CreateGuid() },
            CancellationToken.None);
        _organisation.Removed = true;
        var removed = await sut.PreviewAsync(Command(_fixture.CreateTitle()), CancellationToken.None);

        // Assert
        taken.Status.Should().Be(NewsShowCreateStatus.Conflict);
        taken.Id.Should().Be(existing.Id);
        missing.Status.Should().Be(NewsShowCreateStatus.OrganisationNotFound);
        removed.Status.Should().Be(NewsShowCreateStatus.BadRequest);
    }

    [Fact(DisplayName = "A refused trial create still answers 200, naming the show that holds the name.")]
    public async Task handler_returns_the_refusal()
    {
        // Arrange
        var existing = new NewsShow(_fixture.CreateTitle()) { NewsOrganisationId = _organisation.Id };
        _shows.Add(existing);
        _mocker.Use<INewsShowCreatePreviewService>(Sut());
        var ctx = _mocker.GetMock<IHandlerContext>();
        ctx.Setup(c => c.Ok(It.IsAny<NewsShowCreatePreviewResponse>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((HttpResponseData)null!);

        // Act
        await _mocker.CreateInstance<PostNewsShowCreatePreviewHandler>()
            .Handle(ctx.Object, Command(existing.Name), CancellationToken.None);

        // Assert
        ctx.Verify(c => c.Ok(
            It.Is<NewsShowCreatePreviewResponse>(r =>
                !r.WouldBeAccepted && r.ExistingNewsShowId == existing.Id && r.Error != null),
            It.IsAny<CancellationToken>()), Times.Once);
    }
}
