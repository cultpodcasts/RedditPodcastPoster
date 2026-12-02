using System.Linq.Expressions;
using Api.Models;
using Api.Services.Catalogue;
using Api.Services.News;
using Api.Services.YouTube;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Cosmos;
using RedditPodcastPoster.Models.News;
using RedditPodcastPoster.Persistence.Abstractions.FileKeys;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.PodcastServices.YouTube.Playlist;
using Xunit;

namespace FunctionHost.Tests.Api.Services.News;

/// <summary>
/// #1642: curator create, get, list-by-organisation, and patch rules for <see cref="NewsShow"/>.
/// </summary>
public class NewsShowServiceRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private readonly List<NewsOrganisation> _organisations = [];
    private readonly List<NewsShow> _shows = [];
    private readonly List<NewsShow> _savedShows = [];
    private readonly YouTubePlaylistValidation? _playlistCheck = null;
    private ServiceIdConflict? _serviceIdConflict;

    public NewsShowServiceRules()
    {
        var orgRepo = _mocker.GetMock<INewsOrganisationRepository>();
        orgRepo
            .Setup(r => r.GetNewsOrganisation(It.IsAny<Guid>()))
            .ReturnsAsync((Guid id) => _organisations.SingleOrDefault(o => o.Id == id));

        var showRepo = _mocker.GetMock<INewsShowRepository>();
        showRepo
            .Setup(r => r.GetNewsShow(It.IsAny<Guid>()))
            .ReturnsAsync((Guid id) => _shows.SingleOrDefault(s => s.Id == id));
        showRepo
            .Setup(r => r.GetAllBy(It.IsAny<Expression<Func<NewsShow, bool>>>()))
            .Returns((Expression<Func<NewsShow, bool>> selector) =>
                _shows.Where(selector.Compile()).ToAsyncEnumerable());
        showRepo
            .Setup(r => r.GetByNewsOrganisationId(It.IsAny<Guid>()))
            .Returns((Guid orgId) => _shows.Where(s => s.NewsOrganisationId == orgId).ToAsyncEnumerable());
        showRepo
            .Setup(r => r.Save(It.IsAny<NewsShow>()))
            .Callback<NewsShow>(show =>
            {
                _savedShows.Add(show);
                var idx = _shows.FindIndex(s => s.Id == show.Id);
                if (idx >= 0) _shows[idx] = show;
                else _shows.Add(show);
            })
            .Returns(Task.CompletedTask);

        _mocker.GetMock<IFileKeyAllocator>()
            .Setup(a => a.Allocate(FileKeyKind.NewsShow, It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string?>()))
            .ReturnsAsync((FileKeyKind _, string name, Guid id, string? _) =>
                FileKeyFactory.GetNewsShowFileKey(name, id));

        _mocker.GetMock<IYouTubePlaylistGuard>()
            .Setup(g => g.Check(It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => _playlistCheck);
        _mocker.GetMock<IYouTubePlaylistGuard>()
            .Setup(g => g.CheckChannelOwnsPlaylist(It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => _playlistCheck);

        _mocker.GetMock<IServiceIdsUniqueness>()
            .Setup(u => u.FindConflict(It.IsAny<Guid>(), It.IsAny<ServiceIdsChange>()))
            .ReturnsAsync(() => _serviceIdConflict);

        _mocker.GetMock<ILogger<NewsShowService>>();
    }

    private NewsOrganisation SeedOrganisation(Action<NewsOrganisation>? configure = null)
    {
        var org = new NewsOrganisation(_fixture.CreateTitle()) { Id = _fixture.CreateGuid() };
        configure?.Invoke(org);
        _organisations.Add(org);
        return org;
    }

    private NewsShow SeedShow(NewsOrganisation org, string? name = null, Action<NewsShow>? configure = null)
    {
        var show = new NewsShow(name ?? _fixture.CreateTitle())
        {
            Id = _fixture.CreateGuid(),
            NewsOrganisationId = org.Id,
            NewsOrganisationName = org.Name
        };
        configure?.Invoke(show);
        _shows.Add(show);
        return show;
    }

    [Fact(DisplayName =
        "Creating a news show under an active organisation allocates a newsshow- file key, denormalises the organisation name, saves the show, and returns Accepted with its id and organisation.")]
    public async Task create_under_active_organisation_succeeds()
    {
        // Arrange
        var org = SeedOrganisation();
        var showName = _fixture.CreateTitle();
        var description = _fixture.Create<string>();
        var sut = _mocker.CreateInstance<NewsShowService>();

        // Act
        var result = await sut.CreateAsync(new NewsShowCreateRequest
        {
            Name = $"  {showName}  ",
            NewsOrganisationId = org.Id,
            Description = description
        }, CancellationToken.None);

        // Assert
        result.Status.Should().Be(NewsShowCreateStatus.Accepted);
        result.Id.Should().NotBeNull();
        result.Name.Should().Be(showName);
        result.NewsOrganisationId.Should().Be(org.Id);
        result.NewsOrganisationName.Should().Be(org.Name);
        _savedShows.Should().ContainSingle();
        _savedShows[0].Id.Should().Be(result.Id!.Value);
        _savedShows[0].NewsOrganisationId.Should().Be(org.Id);
        _savedShows[0].NewsOrganisationName.Should().Be(org.Name);
        _savedShows[0].Description.Should().Be(description);
        _savedShows[0].FileKey.Should().StartWith(FileKeyFactory.NewsShowPrefix);
    }

    [Fact(DisplayName =
        "Creating a news show under a missing organisation returns OrganisationNotFound and writes nothing.")]
    public async Task create_under_missing_organisation_returns_not_found()
    {
        // Arrange
        var sut = _mocker.CreateInstance<NewsShowService>();

        // Act
        var result = await sut.CreateAsync(new NewsShowCreateRequest
        {
            Name = _fixture.CreateTitle(),
            NewsOrganisationId = _fixture.CreateGuid()
        }, CancellationToken.None);

        // Assert
        result.Status.Should().Be(NewsShowCreateStatus.OrganisationNotFound);
        _savedShows.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "Creating a news show under a removed organisation is refused as BadRequest and writes nothing.")]
    public async Task create_under_removed_organisation_returns_bad_request()
    {
        // Arrange
        var org = SeedOrganisation(o => o.Removed = true);
        var sut = _mocker.CreateInstance<NewsShowService>();

        // Act
        var result = await sut.CreateAsync(new NewsShowCreateRequest
        {
            Name = _fixture.CreateTitle(),
            NewsOrganisationId = org.Id
        }, CancellationToken.None);

        // Assert
        result.Status.Should().Be(NewsShowCreateStatus.BadRequest);
        _savedShows.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "Creating a news show with a duplicate name (case-insensitive) returns Conflict naming the existing show and writes nothing.")]
    public async Task create_with_duplicate_name_returns_conflict()
    {
        // Arrange
        var org = SeedOrganisation();
        var existing = SeedShow(org);
        var sut = _mocker.CreateInstance<NewsShowService>();

        // Act
        var result = await sut.CreateAsync(new NewsShowCreateRequest
        {
            Name = existing.Name.ToUpperInvariant(),
            NewsOrganisationId = org.Id
        }, CancellationToken.None);

        // Assert
        result.Status.Should().Be(NewsShowCreateStatus.Conflict);
        result.Id.Should().Be(existing.Id);
        result.Name.Should().Be(existing.Name);
        _savedShows.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "Creating a news show with a blank name or a name containing '/' is refused as BadRequest and writes nothing.")]
    public async Task create_with_invalid_name_returns_bad_request()
    {
        // Arrange
        var org = SeedOrganisation();
        var sut = _mocker.CreateInstance<NewsShowService>();

        // Act
        var blankResult = await sut.CreateAsync(new NewsShowCreateRequest
        {
            Name = "   ",
            NewsOrganisationId = org.Id
        }, CancellationToken.None);
        var slashResult = await sut.CreateAsync(new NewsShowCreateRequest
        {
            Name = $"{_fixture.CreateTitle()}/{_fixture.CreateTitle()}",
            NewsOrganisationId = org.Id
        }, CancellationToken.None);

        // Assert
        blankResult.Status.Should().Be(NewsShowCreateStatus.BadRequest);
        slashResult.Status.Should().Be(NewsShowCreateStatus.BadRequest);
        _savedShows.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "Getting a news show resolves by guid or unique case-insensitive name, and returns Conflict with ambiguous ids when multiple shows share the name.")]
    public async Task get_resolves_by_id_or_unique_name_and_reports_ambiguity()
    {
        // Arrange
        var org = SeedOrganisation();
        var uniqueShow = SeedShow(org);
        var duplicateName = _fixture.CreateTitle();
        var dupOne = SeedShow(org, duplicateName);
        var dupTwo = SeedShow(org, duplicateName);
        var sut = _mocker.CreateInstance<NewsShowService>();

        // Act
        var byId = await sut.GetAsync(uniqueShow.Id.ToString(), CancellationToken.None);
        var byName = await sut.GetAsync(uniqueShow.Name.ToLowerInvariant(), CancellationToken.None);
        var ambiguous = await sut.GetAsync(duplicateName, CancellationToken.None);
        var missing = await sut.GetAsync(_fixture.CreateGuid().ToString(), CancellationToken.None);

        // Assert
        byId.Status.Should().Be(NewsShowGetStatus.Found);
        byId.NewsShow!.Id.Should().Be(uniqueShow.Id);
        byName.Status.Should().Be(NewsShowGetStatus.Found);
        byName.NewsShow!.Id.Should().Be(uniqueShow.Id);
        ambiguous.Status.Should().Be(NewsShowGetStatus.Conflict);
        ambiguous.AmbiguousIds.Should().BeEquivalentTo([dupOne.Id, dupTwo.Id]);
        missing.Status.Should().Be(NewsShowGetStatus.NotFound);
    }

    [Fact(DisplayName =
        "Listing shows for an organisation returns only that organisation's shows sorted by name, and OrganisationNotFound when the organisation does not exist.")]
    public async Task list_by_organisation_returns_sorted_shows_or_not_found()
    {
        // Arrange
        var orgA = SeedOrganisation();
        var orgB = SeedOrganisation();
        var showZ = SeedShow(orgA, $"Zeta {_fixture.CreateTitle()}");
        var showA = SeedShow(orgA, $"Alpha {_fixture.CreateTitle()}");
        SeedShow(orgB);
        var sut = _mocker.CreateInstance<NewsShowService>();

        // Act
        var found = await sut.ListByOrganisationAsync(orgA.Id, CancellationToken.None);
        var missing = await sut.ListByOrganisationAsync(_fixture.CreateGuid(), CancellationToken.None);

        // Assert
        found.Status.Should().Be(NewsShowListStatus.Found);
        found.Shows!.Select(s => s.Id).Should().Equal(showA.Id, showZ.Id);
        missing.Status.Should().Be(NewsShowListStatus.OrganisationNotFound);
    }

    [Fact(DisplayName =
        "Patching a news show updates publisher fields, service ids, and additional YouTube channels, and refuses when a service id conflicts with another target.")]
    public async Task patch_updates_fields_and_enforces_service_id_uniqueness()
    {
        // Arrange
        var org = SeedOrganisation();
        var show = SeedShow(org);
        var mainChannel = _fixture.CreateYouTubeChannelId();
        var extraChannel = _fixture.CreateYouTubeChannelId();
        var newDescription = _fixture.Create<string>();
        var sut = _mocker.CreateInstance<NewsShowService>();

        // Act
        var okResult = await sut.UpdateAsync(new NewsShowChangeRequestWrapper(show.Id, new NewsShowChangeRequest
        {
            Description = newDescription,
            YouTubeChannelId = mainChannel,
            AdditionalYouTubeChannels = [new AdditionalYouTubeChannelChange(extraChannel)]
        }), CancellationToken.None);

        var conflictingId = _fixture.CreateGuid();
        _serviceIdConflict = new ServiceIdConflict("youTubeChannelId", "Channel already owned", [conflictingId]);
        var conflictResult = await sut.UpdateAsync(new NewsShowChangeRequestWrapper(show.Id, new NewsShowChangeRequest
        {
            YouTubeChannelId = _fixture.CreateYouTubeChannelId()
        }), CancellationToken.None);

        // Assert
        okResult.Status.Should().Be(NewsShowUpdateStatus.Accepted);
        show.Description.Should().Be(newDescription);
        show.Indexing!.YouTubeChannelId.Should().Be(mainChannel);
        show.AdditionalYouTubeChannelIdList().Should().Equal(extraChannel);
        conflictResult.Status.Should().Be(NewsShowUpdateStatus.Conflict);
        conflictResult.ConflictingIds.Should().Equal(conflictingId);
    }
}
