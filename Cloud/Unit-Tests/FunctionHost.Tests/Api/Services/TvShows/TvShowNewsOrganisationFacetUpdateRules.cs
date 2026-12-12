using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Moq.AutoMock;
using Api.Models;
using Api.Services.TvShows;
using RedditPodcastPoster.Catalogue.Identity;
using RedditPodcastPoster.EntitySearchIndexer.D1Search;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.News;
using RedditPodcastPoster.Models.TvShows;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.Tmdb.Models;
using Xunit;

namespace FunctionHost.Tests.Api.Services.TvShows;

/// <summary>The curator PATCH of a TV show's belongs-to-news-org facet (#1414 / #1658).</summary>
public class TvShowNewsOrganisationFacetUpdateRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private readonly SearchCleanupMock _search = new();
    private TvShow? _saved;

    public TvShowNewsOrganisationFacetUpdateRules()
    {
        _mocker.Use(NullLogger<TvShowService>.Instance);
        _mocker.Use(_search.Cleanup);
        _mocker.GetMock<ITvShowRepository>().SetupSaveViaReplace(show => _saved = show);
        _mocker.GetMock<ITvShowEpisodeRepository>()
            .Setup(r => r.GetByTvShowId(It.IsAny<Guid>()))
            .Returns(() => new List<TvShowEpisode>().ToAsyncEnumerable());
        _mocker.GetMock<IIdentityMetadataEnricher>()
            .Setup(e => e.FetchTvShowAsync(It.IsAny<int?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((TmdbShowMetadata?)null);
    }

    private TvShow CreateShow(Guid? facet = null)
    {
        var show = new TvShow("Synthetic Dateline") { Id = _fixture.CreateGuid(), NewsOrganisationId = facet };
        _mocker.GetMock<ITvShowRepository>().Setup(r => r.GetTvShow(show.Id)).ReturnsAsync(show);
        return show;
    }

    private void OrganisationExists(Guid id) =>
        _mocker.GetMock<INewsOrganisationRepository>()
            .Setup(r => r.GetNewsOrganisation(id))
            .ReturnsAsync(new NewsOrganisation("Synthetic News") { Id = id });

    private Task<TvShowUpdateResult> Update(TvShow show, TvShowChangeRequest change) =>
        _mocker.CreateInstance<TvShowService>()
            .UpdateAsync(new TvShowChangeRequestWrapper(show.Id, change), CancellationToken.None);

    [Fact(DisplayName =
        "PATCH TV show with an existing news organisation id saves it as the show's belongs-to-news-org facet.")]
    public async Task existing_organisation_is_saved_as_the_facet()
    {
        // Arrange
        var organisationId = _fixture.CreateGuid();
        OrganisationExists(organisationId);
        var show = CreateShow();

        // Act
        var result = await Update(show, new TvShowChangeRequest { NewsOrganisationId = organisationId });

        // Assert
        result.Status.Should().Be(TvShowUpdateStatus.Accepted);
        _saved!.NewsOrganisationId.Should().Be(organisationId);
    }

    [Fact(DisplayName =
        "PATCH TV show with an id that is not a news organisation is a 400 and saves nothing, because a facet must point at a real organisation.")]
    public async Task unknown_organisation_is_a_bad_request_and_saves_nothing()
    {
        // Arrange
        var missing = _fixture.CreateGuid();
        _mocker.GetMock<INewsOrganisationRepository>()
            .Setup(r => r.GetNewsOrganisation(missing)).ReturnsAsync((NewsOrganisation?)null);
        var show = CreateShow();

        // Act
        var result = await Update(show, new TvShowChangeRequest { NewsOrganisationId = missing });

        // Assert
        result.Status.Should().Be(TvShowUpdateStatus.BadRequest);
        _saved.Should().BeNull();
        show.NewsOrganisationId.Should().BeNull();
    }

    [Fact(DisplayName =
        "PATCH TV show with an empty id clears the facet without looking the organisation up.")]
    public async Task empty_id_clears_the_facet()
    {
        // Arrange
        var show = CreateShow(_fixture.CreateGuid());

        // Act
        var result = await Update(show, new TvShowChangeRequest { NewsOrganisationId = Guid.Empty });

        // Assert
        result.Status.Should().Be(TvShowUpdateStatus.Accepted);
        _saved!.NewsOrganisationId.Should().BeNull();
        _mocker.GetMock<INewsOrganisationRepository>()
            .Verify(r => r.GetNewsOrganisation(It.IsAny<Guid>()), Times.Never);
    }

    [Fact(DisplayName =
        "PATCH TV show that omits newsOrganisationId keeps the stored facet, because PATCH only changes the fields it is given.")]
    public async Task omitted_id_keeps_the_facet()
    {
        // Arrange
        var kept = _fixture.CreateGuid();
        var show = CreateShow(kept);

        // Act
        var result = await Update(show, new TvShowChangeRequest { HashTag = "#Keep" });

        // Assert
        result.Status.Should().Be(TvShowUpdateStatus.Accepted);
        _saved!.NewsOrganisationId.Should().Be(kept);
    }

    [Fact(DisplayName =
        "PATCH TV show that sets its news organisation re-pushes the show's episodes to D1 synchronously after the save, " +
        "because no episode _ts changes and the drip would never send them.")]
    public async Task changing_the_facet_repushes_the_shows_episodes()
    {
        // Arrange
        var organisationId = _fixture.CreateGuid();
        OrganisationExists(organisationId);
        var show = CreateShow();
        TvShow? savedWhenPushed = null;
        _mocker.GetMock<ID1SearchTvShowRepush>()
            .Setup(r => r.Repush(It.IsAny<TvShow>(), It.IsAny<CancellationToken>()))
            .Callback(() => savedWhenPushed = _saved)
            .ReturnsAsync(D1SearchTvShowRepushResult.Empty);

        // Act
        var result = await Update(show, new TvShowChangeRequest { NewsOrganisationId = organisationId });

        // Assert
        result.Status.Should().Be(TvShowUpdateStatus.Accepted);
        _mocker.GetMock<ID1SearchTvShowRepush>().Verify(
            r => r.Repush(It.Is<TvShow>(s => s.Id == show.Id && s.NewsOrganisationId == organisationId),
                It.IsAny<CancellationToken>()),
            Times.Once);
        savedWhenPushed.Should().BeSameAs(_saved, "the push runs after the save, never before it");
    }

    [Fact(DisplayName =
        "PATCH TV show that clears its news organisation re-pushes the show's episodes so D1 drops the facet.")]
    public async Task clearing_the_facet_repushes_the_shows_episodes()
    {
        // Arrange
        var show = CreateShow(_fixture.CreateGuid());

        // Act
        await Update(show, new TvShowChangeRequest { NewsOrganisationId = Guid.Empty });

        // Assert
        _mocker.GetMock<ID1SearchTvShowRepush>().Verify(
            r => r.Repush(It.Is<TvShow>(s => s.NewsOrganisationId == null), It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact(DisplayName =
        "PATCH TV show that leaves its news organisation unchanged, or does not mention it, does not re-push to D1.")]
    public async Task unchanged_facet_does_not_repush()
    {
        // Arrange
        var kept = _fixture.CreateGuid();
        OrganisationExists(kept);
        var show = CreateShow(kept);

        // Act
        await Update(show, new TvShowChangeRequest { NewsOrganisationId = kept });
        await Update(show, new TvShowChangeRequest { HashTag = "#Keep" });

        // Assert
        _mocker.GetMock<ID1SearchTvShowRepush>().Verify(
            r => r.Repush(It.IsAny<TvShow>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact(DisplayName =
        "PATCH TV show whose D1 re-push fails is still accepted and the facet is saved, because the push failure is " +
        "queued for the retry job and must never lose the curator's change.")]
    public async Task a_failed_repush_does_not_lose_the_change()
    {
        // Arrange
        var organisationId = _fixture.CreateGuid();
        OrganisationExists(organisationId);
        var show = CreateShow();
        _mocker.GetMock<ID1SearchTvShowRepush>()
            .Setup(r => r.Repush(It.IsAny<TvShow>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new D1SearchTvShowRepushResult(3, 3));

        // Act
        var result = await Update(show, new TvShowChangeRequest { NewsOrganisationId = organisationId });

        // Assert
        result.Status.Should().Be(TvShowUpdateStatus.Accepted);
        _saved!.NewsOrganisationId.Should().Be(organisationId);
    }

    [Fact(DisplayName =
        "PATCH TV show with an unknown news organisation is refused before the save and does not re-push to D1.")]
    public async Task refused_change_does_not_repush()
    {
        // Arrange
        var missing = _fixture.CreateGuid();
        _mocker.GetMock<INewsOrganisationRepository>()
            .Setup(r => r.GetNewsOrganisation(missing)).ReturnsAsync((NewsOrganisation?)null);
        var show = CreateShow();

        // Act
        await Update(show, new TvShowChangeRequest { NewsOrganisationId = missing });

        // Assert
        _mocker.GetMock<ID1SearchTvShowRepush>().Verify(
            r => r.Repush(It.IsAny<TvShow>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact(DisplayName =
        "PATCH TV show that sets its news organisation and removes the show in the same request does not re-push, " +
        "because its episodes are not indexed and the cascade deletes them.")]
    public async Task removing_the_show_skips_the_repush()
    {
        // Arrange
        var organisationId = _fixture.CreateGuid();
        OrganisationExists(organisationId);
        var show = CreateShow();

        // Act
        await Update(show, new TvShowChangeRequest { NewsOrganisationId = organisationId, Removed = true });

        // Assert
        _mocker.GetMock<ID1SearchTvShowRepush>().Verify(
            r => r.Repush(It.IsAny<TvShow>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact(DisplayName =
        "PATCH TV show whose D1 re-push is cancelled after the save is still accepted, because the change is saved.")]
    public async Task a_cancelled_repush_still_accepts_the_saved_change()
    {
        // Arrange
        var organisationId = _fixture.CreateGuid();
        OrganisationExists(organisationId);
        var show = CreateShow();
        _mocker.GetMock<ID1SearchTvShowRepush>()
            .Setup(r => r.Repush(It.IsAny<TvShow>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new OperationCanceledException());

        // Act
        var result = await Update(show, new TvShowChangeRequest { NewsOrganisationId = organisationId });

        // Assert
        result.Status.Should().Be(TvShowUpdateStatus.Accepted);
        _saved!.NewsOrganisationId.Should().Be(organisationId);
    }

    [Fact(DisplayName =
        "PATCH TV show whose save never wins the ETag race is not saved and does not re-push to D1.")]
    public async Task an_unsaved_change_does_not_repush()
    {
        // Arrange
        var organisationId = _fixture.CreateGuid();
        OrganisationExists(organisationId);
        var show = CreateShow();
        _mocker.GetMock<ITvShowRepository>()
            .Setup(r => r.TryReplace(It.IsAny<TvShow>(), It.IsAny<string>()))
            .ReturnsAsync(false);

        // Act
        var result = await Update(show, new TvShowChangeRequest { NewsOrganisationId = organisationId });

        // Assert
        result.Status.Should().Be(TvShowUpdateStatus.Failed);
        _mocker.GetMock<ID1SearchTvShowRepush>().Verify(
            r => r.Repush(It.IsAny<TvShow>(), It.IsAny<CancellationToken>()), Times.Never);
    }
}
