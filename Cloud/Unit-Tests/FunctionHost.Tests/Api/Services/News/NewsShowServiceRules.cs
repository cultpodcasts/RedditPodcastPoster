using System.Linq.Expressions;
using Api.Models;
using Api.Services.Catalogue;
using Api.Services.Episodes;
using Api.Services.News;
using Api.Services.YouTube;
using Azure;
using Azure.Search.Documents;
using Azure.Search.Documents.Models;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.CloudflareRedirect.Models;
using RedditPodcastPoster.CloudflareRedirect.Services;
using RedditPodcastPoster.Episodes.TestSupport.Fakes;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Models.Cosmos;
using RedditPodcastPoster.Models.News;
using RedditPodcastPoster.Persistence.Abstractions.FileKeys;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.PodcastServices.YouTube.Playlist;
using Xunit;

namespace FunctionHost.Tests.Api.Services.News;

/// <summary>
/// #1642: curator create (under the organisation's indexing lease), get, list-by-organisation, and patch rules for
/// <see cref="NewsShow"/>.
/// </summary>
public class NewsShowServiceRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private readonly List<NewsOrganisation> _organisations = [];
    private readonly List<NewsShow> _shows = [];
    private readonly List<NewsShow> _savedShows = [];
    private readonly List<NewsReport> _reports = [];
    private readonly List<NewsReport> _savedReports = [];
    private readonly List<Guid> _deletedSearchIds = [];
    private readonly Mock<SearchClient> _searchClient = new();
    private readonly InMemoryParentIndexingLockStore _locks = new();
    private YouTubePlaylistValidation? _playlistCheck;
    private YouTubePlaylistValidation? _channelOwnsPlaylistCheck;
    private ServiceIdConflict? _serviceIdConflict;
    private Func<ServiceIdsChange, ServiceIdConflict?>? _serviceIdConflictFor;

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

        _mocker.GetMock<INewsReportRepository>()
            .Setup(r => r.GetByNewsOrganisationId(
                It.IsAny<Guid>(), It.IsAny<Expression<Func<NewsReport, bool>>>()))
            .Returns((Guid orgId, Expression<Func<NewsReport, bool>> selector) =>
                _reports.Where(r => r.NewsOrganisationId == orgId).Where(selector.Compile()).ToAsyncEnumerable());
        _mocker.GetMock<INewsReportRepository>()
            .Setup(r => r.Save(It.IsAny<IEnumerable<NewsReport>>()))
            .Callback<IEnumerable<NewsReport>>(reports => _savedReports.AddRange(reports))
            .Returns(Task.CompletedTask);
        _searchClient
            .Setup(c => c.DeleteDocumentsAsync(
                It.IsAny<string>(), It.IsAny<IEnumerable<string>>(), It.IsAny<IndexDocumentsOptions>(),
                It.IsAny<CancellationToken>()))
            .Callback<string, IEnumerable<string>, IndexDocumentsOptions, CancellationToken>(
                (_, ids, _, _) => _deletedSearchIds.AddRange(ids.Select(Guid.Parse)))
            .ReturnsAsync(Response.FromValue(
                SearchModelFactory.IndexDocumentsResult([SearchModelFactory.IndexingResult("id", null, true, 200)]),
                Mock.Of<Response>()));
        _mocker.Use(new EpisodeSearchIndexCleanup(
            _searchClient.Object, _mocker.GetMock<RedditPodcastPoster.EntitySearchIndexer.D1Search.ID1SearchSyncClient>().Object, NullLogger<EpisodeSearchIndexCleanup>.Instance));

        _mocker.GetMock<IFileKeyAllocator>()
            .Setup(a => a.Allocate(FileKeyKind.NewsShow, It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string?>()))
            .ReturnsAsync((FileKeyKind _, string name, Guid id, string? _) =>
                FileKeyFactory.GetNewsShowFileKey(name, id));

        _mocker.GetMock<IYouTubePlaylistGuard>()
            .Setup(g => g.Check(It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => _playlistCheck);
        _mocker.GetMock<IYouTubePlaylistGuard>()
            .Setup(g => g.CheckChannelOwnsPlaylist(It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => _channelOwnsPlaylistCheck);

        _mocker.GetMock<IServiceIdsUniqueness>()
            .Setup(u => u.FindConflict(It.IsAny<Guid>(), It.IsAny<ServiceIdsChange>()))
            .ReturnsAsync((Guid _, ServiceIdsChange change) => _serviceIdConflictFor?.Invoke(change) ?? _serviceIdConflict);

        _mocker.Use<IParentIndexingLockStore>(_locks);
        _mocker.GetMock<TimeProvider>()
            .Setup(t => t.GetUtcNow())
            .Returns(new DateTimeOffset(DomainTestFixture.UtcToday, TimeSpan.Zero));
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

    [Theory(DisplayName = "Creating a news show trims each comma-separated search term and drops empty items.")]
    [InlineData(" alpha , ,beta gamma ,", "alpha, beta gamma")]
    [InlineData(" , ", "")]
    [InlineData(null, "")]
    public async Task create_trims_search_terms(string? sent, string saved)
    {
        // Arrange
        var org = SeedOrganisation();
        var sut = _mocker.CreateInstance<NewsShowService>();

        // Act
        await sut.CreateAsync(new NewsShowCreateCommand
        {
            Name = _fixture.CreateTitle(),
            NewsOrganisationId = org.Id,
            SearchTerms = sent
        }, CancellationToken.None);

        // Assert
        _savedShows.Should().ContainSingle().Which.SearchTerms.Should().Be(saved);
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
        var result = await sut.CreateAsync(new NewsShowCreateCommand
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
        "Creating a news show whose name is a live newsshow/{name} redirect source (left by a rename) is refused as RedirectConflict naming the blocking key and its target, and nothing is saved or allocated, so the new show's URLs cannot be redirected to another show (#1768).")]
    public async Task create_refused_when_name_is_a_live_news_show_redirect_source()
    {
        // Arrange
        var org = SeedOrganisation();
        var name = _fixture.CreateTitle();
        var target = _fixture.CreateTitle();
        _mocker.GetMock<ICatalogueNameRedirectGuard>()
            .Setup(r => r.Check(CatalogueRedirectKind.NewsShow, name))
            .ReturnsAsync(new CatalogueNameRedirectCheck(
                CatalogueNameRedirectOutcome.Blocked,
                $"The name '{name}' is a live redirect source ('newsshow/{name}' -> '{target}')",
                $"newsshow/{name}",
                target));
        var sut = _mocker.CreateInstance<NewsShowService>();

        // Act
        var result = await sut.CreateAsync(new NewsShowCreateCommand { Name = $" {name} ", NewsOrganisationId = org.Id },
            CancellationToken.None);

        // Assert
        result.Status.Should().Be(NewsShowCreateStatus.RedirectConflict);
        result.Id.Should().BeNull();
        result.RedirectKey.Should().Be($"newsshow/{name}");
        result.RedirectTarget.Should().Be(target);
        result.Error.Should().Contain($"newsshow/{name}").And.Contain(target);
        _savedShows.Should().BeEmpty();
        _mocker.GetMock<IFileKeyAllocator>().Verify(
            a => a.Allocate(It.IsAny<FileKeyKind>(), It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string?>()),
            Times.Never);
    }

    [Fact(DisplayName =
        "Creating a news show is allowed when no redirect starts at its name, or when the only match is a key of another kind (the redirect store is asked about the newsshow/ kind only), and the show is saved (#1768).")]
    public async Task create_allowed_when_no_news_show_redirect_blocks_the_name()
    {
        // Arrange
        var org = SeedOrganisation();
        var redirects = _mocker.GetMock<ICatalogueNameRedirectGuard>();
        redirects
            .Setup(r => r.Check(It.IsAny<CatalogueRedirectKind>(), It.IsAny<string>()))
            .ReturnsAsync(new CatalogueNameRedirectCheck());
        var sut = _mocker.CreateInstance<NewsShowService>();
        var name = _fixture.CreateTitle();

        // Act
        var result = await sut.CreateAsync(new NewsShowCreateCommand { Name = name, NewsOrganisationId = org.Id },
            CancellationToken.None);

        // Assert
        result.Status.Should().Be(NewsShowCreateStatus.Accepted);
        _savedShows.Should().ContainSingle();
        redirects.Verify(r => r.Check(CatalogueRedirectKind.NewsShow, name), Times.Once);
        redirects.Verify(r => r.Check(
            It.Is<CatalogueRedirectKind>(k => k != CatalogueRedirectKind.NewsShow), It.IsAny<string>()), Times.Never);
    }

    [Fact(DisplayName =
        "When the redirect store cannot be read, creating a news show is refused as RedirectCheckUnavailable (retryable, 503) and nothing is saved, as a rename fails and changes nothing when the same read fails (#1768).")]
    public async Task create_refused_when_the_redirect_store_cannot_be_read()
    {
        // Arrange
        var org = SeedOrganisation();
        _mocker.GetMock<ICatalogueNameRedirectGuard>()
            .Setup(r => r.Check(It.IsAny<CatalogueRedirectKind>(), It.IsAny<string>()))
            .ReturnsAsync(new CatalogueNameRedirectCheck(
                CatalogueNameRedirectOutcome.Unavailable,
                "The redirect store could not be checked, so the news show was not created. Retry shortly"));
        var sut = _mocker.CreateInstance<NewsShowService>();

        // Act
        var result = await sut.CreateAsync(
            new NewsShowCreateCommand { Name = _fixture.CreateTitle(), NewsOrganisationId = org.Id },
            CancellationToken.None);

        // Assert
        result.Status.Should().Be(NewsShowCreateStatus.RedirectCheckUnavailable);
        result.Error.Should().NotBeNullOrWhiteSpace();
        _savedShows.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "An existing news show with the same name is still reported as a name Conflict (carrying the existing show, so an interrupted TV-to-news move can resume) before the redirect store is consulted (#1768).")]
    public async Task existing_show_name_conflict_is_reported_before_the_redirect_check()
    {
        // Arrange
        var org = SeedOrganisation();
        var existing = SeedShow(org);
        var sut = _mocker.CreateInstance<NewsShowService>();

        // Act
        var result = await sut.CreateAsync(
            new NewsShowCreateCommand { Name = existing.Name, NewsOrganisationId = org.Id }, CancellationToken.None);

        // Assert
        result.Status.Should().Be(NewsShowCreateStatus.Conflict);
        result.Id.Should().Be(existing.Id);
        _mocker.GetMock<ICatalogueNameRedirectGuard>().Verify(
            r => r.Check(It.IsAny<CatalogueRedirectKind>(), It.IsAny<string>()), Times.Never);
    }

    private NewsReport SeedReport(NewsOrganisation org, NewsShow? show = null)
    {
        var report = new NewsReport(_fixture.CreateTitle())
        {
            Id = _fixture.CreateGuid(),
            NewsOrganisationId = org.Id,
            NewsShowId = show?.Id
        };
        _reports.Add(report);
        return report;
    }

    private Task<NewsShowUpdateResult> Patch(NewsShow show, global::Api.Models.NewsShowChangeRequest change) =>
        _mocker.CreateInstance<NewsShowService>()
            .UpdateAsync(new NewsShowChangeRequestWrapper(show.Id, change), CancellationToken.None);

    [Fact(DisplayName =
        "While the organisation's indexing lease is held (it is being indexed or deleted) creating a news show is refused as Busy and nothing is saved, so a show can never be created between the delete's child count and its delete.")]
    public async Task create_while_organisation_lease_is_held_is_refused_as_busy()
    {
        // Arrange
        var org = SeedOrganisation();
        await _locks.TryAcquire(org.Id, DomainTestFixture.UtcToday, TimeSpan.FromMinutes(5), ParentIndexingLock.SourceHourly);
        var sut = _mocker.CreateInstance<NewsShowService>();

        // Act
        var result = await sut.CreateAsync(new NewsShowCreateCommand
        {
            Name = _fixture.CreateTitle(),
            NewsOrganisationId = org.Id
        }, CancellationToken.None);

        // Assert
        result.Status.Should().Be(NewsShowCreateStatus.Busy);
        result.Id.Should().BeNull();
        _savedShows.Should().BeEmpty();
        _mocker.GetMock<IFileKeyAllocator>().Verify(
            a => a.Allocate(It.IsAny<FileKeyKind>(), It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string?>()),
            Times.Never);
    }

    [Fact(DisplayName =
        "Creating a news show releases the organisation's indexing lease when it finishes, so the organisation can then be indexed or deleted.")]
    public async Task create_releases_the_organisation_lease()
    {
        // Arrange
        var org = SeedOrganisation();
        var sut = _mocker.CreateInstance<NewsShowService>();

        // Act
        var result = await sut.CreateAsync(new NewsShowCreateCommand
        {
            Name = _fixture.CreateTitle(),
            NewsOrganisationId = org.Id
        }, CancellationToken.None);
        var reacquired = await _locks.TryAcquire(
            org.Id, DomainTestFixture.UtcToday, TimeSpan.FromMinutes(5), ParentIndexingLock.SourceHourly);

        // Assert
        result.Status.Should().Be(NewsShowCreateStatus.Accepted);
        reacquired.Outcome.Should().NotBe(ParentIndexingLockOutcome.AlreadyRunning);
    }

    [Fact(DisplayName =
        "Creating a news show under a missing organisation returns OrganisationNotFound and writes nothing.")]
    public async Task create_under_missing_organisation_returns_not_found()
    {
        // Arrange
        var sut = _mocker.CreateInstance<NewsShowService>();

        // Act
        var result = await sut.CreateAsync(new NewsShowCreateCommand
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
        var result = await sut.CreateAsync(new NewsShowCreateCommand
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
        var result = await sut.CreateAsync(new NewsShowCreateCommand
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
        var blankResult = await sut.CreateAsync(new NewsShowCreateCommand
        {
            Name = "   ",
            NewsOrganisationId = org.Id
        }, CancellationToken.None);
        var slashResult = await sut.CreateAsync(new NewsShowCreateCommand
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
        "Patching a news show updates publisher fields, service ids, and additional YouTube channels, and returns Accepted.")]
    public async Task patch_updates_fields_service_ids_and_additional_channels()
    {
        // Arrange
        var org = SeedOrganisation();
        var show = SeedShow(org);
        var mainChannel = _fixture.CreateYouTubeChannelId();
        var extraChannel = _fixture.CreateYouTubeChannelId();
        var newDescription = _fixture.Create<string>();

        // Act
        var result = await Patch(show, new global::Api.Models.NewsShowChangeRequest
        {
            Description = newDescription,
            YouTubeChannelId = mainChannel,
            AdditionalYouTubeChannels = [new AdditionalYouTubeChannelChange(extraChannel)]
        });

        // Assert
        result.Status.Should().Be(NewsShowUpdateStatus.Accepted);
        show.Description.Should().Be(newDescription);
        show.Indexing!.YouTubeChannelId.Should().Be(mainChannel);
        show.AdditionalYouTubeChannelIdList().Should().Equal(extraChannel);
        _savedShows.Should().ContainSingle();
    }

    [Fact(DisplayName =
        "Patching an unknown news show returns NotFound and saves nothing.")]
    public async Task patch_unknown_show_returns_not_found()
    {
        // Arrange
        var sut = _mocker.CreateInstance<NewsShowService>();

        // Act
        var result = await sut.UpdateAsync(
            new NewsShowChangeRequestWrapper(_fixture.CreateGuid(), new global::Api.Models.NewsShowChangeRequest
            {
                Description = _fixture.Create<string>()
            }),
            CancellationToken.None);

        // Assert
        result.Status.Should().Be(NewsShowUpdateStatus.NotFound);
        _savedShows.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "Patching with both additionalYouTubeChannels and additionalYouTubeChannelIds is refused as BadRequest with the invalid-channel code, and nothing is saved.")]
    public async Task patch_with_both_additional_channel_forms_is_refused()
    {
        // Arrange
        var org = SeedOrganisation();
        var show = SeedShow(org);
        var channelId = _fixture.CreateYouTubeChannelId();

        // Act
        var result = await Patch(show, new global::Api.Models.NewsShowChangeRequest
        {
            AdditionalYouTubeChannels = [new AdditionalYouTubeChannelChange(channelId)],
            AdditionalYouTubeChannelIds = [channelId]
        });

        // Assert
        result.Status.Should().Be(NewsShowUpdateStatus.BadRequest);
        result.Code.Should().Be(AdditionalYouTubeChannels.InvalidChannelIdCode);
        _savedShows.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "Patching an additional channel that duplicates the main youTubeChannelId is refused as BadRequest with the main-channel code, and nothing is saved.")]
    public async Task patch_with_additional_channel_equal_to_main_channel_is_refused()
    {
        // Arrange
        var org = SeedOrganisation();
        var show = SeedShow(org);
        var channelId = _fixture.CreateYouTubeChannelId();

        // Act
        var result = await Patch(show, new global::Api.Models.NewsShowChangeRequest
        {
            YouTubeChannelId = channelId,
            AdditionalYouTubeChannels = [new AdditionalYouTubeChannelChange(channelId)]
        });

        // Assert
        result.Status.Should().Be(NewsShowUpdateStatus.BadRequest);
        result.Code.Should().Be(AdditionalYouTubeChannels.MainChannelCode);
        _savedShows.Should().BeEmpty();
    }

    public static TheoryData<YouTubePlaylistValidationStatus, NewsShowUpdateStatus> PlaylistRefusals() =>
        new()
        {
            { YouTubePlaylistValidationStatus.PlaylistNotFound, NewsShowUpdateStatus.BadRequest },
            { YouTubePlaylistValidationStatus.InvalidPlaylistId, NewsShowUpdateStatus.BadRequest },
            { YouTubePlaylistValidationStatus.LookupFailed, NewsShowUpdateStatus.ServiceUnavailable }
        };

    [Theory(DisplayName =
        "When the main YouTube playlist check refuses, a patch returns BadRequest for a permanent refusal and ServiceUnavailable for a retryable lookup failure, with the validation code, and nothing is saved.")]
    [MemberData(nameof(PlaylistRefusals))]
    public async Task patch_main_playlist_refusal_maps_to_bad_request_or_service_unavailable(
        YouTubePlaylistValidationStatus validationStatus,
        NewsShowUpdateStatus expectedStatus)
    {
        // Arrange
        var org = SeedOrganisation();
        var show = SeedShow(org);
        var playlistId = _fixture.Create<string>();
        _playlistCheck = new YouTubePlaylistValidation(validationStatus, playlistId);

        // Act
        var result = await Patch(show, new global::Api.Models.NewsShowChangeRequest { YouTubePlaylistId = playlistId });

        // Assert
        result.Status.Should().Be(expectedStatus);
        result.Code.Should().Be(_playlistCheck.Code);
        _savedShows.Should().BeEmpty();
    }

    [Theory(DisplayName =
        "When an additional channel's playlist check refuses, a patch returns BadRequest for a permanent refusal and ServiceUnavailable for a retryable lookup failure, naming the channel, and nothing is saved.")]
    [MemberData(nameof(PlaylistRefusals))]
    public async Task patch_additional_channel_playlist_refusal_maps_to_bad_request_or_service_unavailable(
        YouTubePlaylistValidationStatus validationStatus,
        NewsShowUpdateStatus expectedStatus)
    {
        // Arrange
        var org = SeedOrganisation();
        var show = SeedShow(org);
        var extraChannel = _fixture.CreateYouTubeChannelId();
        var playlistId = _fixture.Create<string>();
        _channelOwnsPlaylistCheck = new YouTubePlaylistValidation(validationStatus, playlistId);

        // Act
        var result = await Patch(show, new global::Api.Models.NewsShowChangeRequest
        {
            AdditionalYouTubeChannels = [new AdditionalYouTubeChannelChange(extraChannel, playlistId)]
        });

        // Assert
        result.Status.Should().Be(expectedStatus);
        result.Code.Should().Be(_channelOwnsPlaylistCheck.Code);
        result.Message.Should().Contain(extraChannel);
        _savedShows.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "Patching a service id that another submit target already owns returns Conflict with the owners' ids, and nothing is saved.")]
    public async Task patch_service_id_conflict_returns_conflict_and_saves_nothing()
    {
        // Arrange
        var org = SeedOrganisation();
        var show = SeedShow(org);
        var conflictingId = _fixture.CreateGuid();
        _serviceIdConflict = new ServiceIdConflict("youTubeChannelId", "Channel already owned", [conflictingId]);

        // Act
        var result = await Patch(show, new global::Api.Models.NewsShowChangeRequest
        {
            YouTubeChannelId = _fixture.CreateYouTubeChannelId()
        });

        // Assert
        result.Status.Should().Be(NewsShowUpdateStatus.Conflict);
        result.ConflictingIds.Should().Equal(conflictingId);
        _savedShows.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "When the main playlist is valid and the show has no youTubeChannelId, the playlist's owner channel becomes the show's youTubeChannelId.")]
    public async Task patch_playlist_owner_is_derived_as_blank_channel()
    {
        // Arrange
        var org = SeedOrganisation();
        var show = SeedShow(org);
        var playlistId = _fixture.Create<string>();
        var ownerChannel = _fixture.CreateYouTubeChannelId();
        _playlistCheck = new YouTubePlaylistValidation(
            YouTubePlaylistValidationStatus.Valid, playlistId, ownerChannel);

        // Act
        var result = await Patch(show, new global::Api.Models.NewsShowChangeRequest { YouTubePlaylistId = playlistId });

        // Assert
        result.Status.Should().Be(NewsShowUpdateStatus.Accepted);
        show.Indexing!.YouTubeChannelId.Should().Be(ownerChannel);
        show.Indexing.YouTubePlaylistId.Should().Be(playlistId);
    }

    [Fact(DisplayName =
        "When the playlist's owner channel is already used by another submit target, the derived youTubeChannelId is skipped but the playlist edit is still saved.")]
    public async Task patch_derived_owner_channel_is_skipped_when_another_target_owns_it()
    {
        // Arrange
        var org = SeedOrganisation();
        var show = SeedShow(org);
        var playlistId = _fixture.Create<string>();
        var ownerChannel = _fixture.CreateYouTubeChannelId();
        _playlistCheck = new YouTubePlaylistValidation(
            YouTubePlaylistValidationStatus.Valid, playlistId, ownerChannel);
        _serviceIdConflictFor = change => change.YouTubeChannelId == ownerChannel
            ? new ServiceIdConflict("youTubeChannelId", "Channel already owned", [_fixture.CreateGuid()])
            : null;

        // Act
        var result = await Patch(show, new global::Api.Models.NewsShowChangeRequest { YouTubePlaylistId = playlistId });

        // Assert
        result.Status.Should().Be(NewsShowUpdateStatus.Accepted);
        show.Indexing!.YouTubePlaylistId.Should().Be(playlistId);
        show.Indexing.YouTubeChannelId.Should().NotBe(ownerChannel);
        _savedShows.Should().ContainSingle();
    }

    [Fact(DisplayName =
        "Patching removed on a news show cascades the show-to-report projection onto reports carrying the show (Accepted, show saved, reports re-projected with the show's removed, and search documents cleaned up), replacing the interim refusal.")]
    public async Task patch_removed_cascades_projection_to_reports_carrying_the_show()
    {
        // Arrange
        var org = SeedOrganisation();
        var show = SeedShow(org);
        var report = SeedReport(org, show);

        // Act
        var result = await Patch(show, new global::Api.Models.NewsShowChangeRequest { Removed = true });

        // Assert
        result.Status.Should().Be(NewsShowUpdateStatus.Accepted);
        _savedShows.Should().ContainSingle();
        show.Removed.Should().Be(true);
        report.ParentRemoved.Should().Be(true);
        _savedReports.Should().ContainSingle().Which.Id.Should().Be(report.Id);
        _deletedSearchIds.Should().Contain(report.Id);
    }

    [Fact(DisplayName =
        "Reports that belong to the organisation's desk or to a different show do not block patching removed on this news show, and non-projection fields still patch while reports carry the show.")]
    public async Task patch_projection_fields_is_allowed_when_no_report_carries_this_show()
    {
        // Arrange
        var org = SeedOrganisation();
        var show = SeedShow(org);
        var otherShow = SeedShow(org);
        SeedReport(org);
        SeedReport(org, otherShow);
        var carriedShow = SeedShow(org);
        SeedReport(org, carriedShow);
        var newDescription = _fixture.Create<string>();

        // Act
        var removed = await Patch(show, new global::Api.Models.NewsShowChangeRequest { Removed = true });
        var description = await Patch(carriedShow, new global::Api.Models.NewsShowChangeRequest { Description = newDescription });

        // Assert
        removed.Status.Should().Be(NewsShowUpdateStatus.Accepted);
        show.Removed.Should().BeTrue();
        description.Status.Should().Be(NewsShowUpdateStatus.Accepted);
        carriedShow.Description.Should().Be(newDescription);
    }

    [Fact(DisplayName =
        "Patching a NewsShow under a Removed NewsOrganisation preserves ParentRemoved=true on every report carrying " +
        "the show even when searchTerms, language, or removed=false changes, and still removes their search documents (#1644).")]
    public async Task patch_show_under_removed_organisation_preserves_parent_removed_and_cleans_search()
    {
        // Arrange
        var org = SeedOrganisation(o => o.Removed = true);
        var show = SeedShow(org, configure: s => s.Removed = true);
        var report = SeedReport(org, show);
        report.SetNewsShowProperties(show, org.Removed);
        report.ParentRemoved.Should().BeTrue();

        // Act
        var result = await Patch(show, new global::Api.Models.NewsShowChangeRequest
        {
            Removed = false,
            SearchTerms = "show terms",
            Language = "fr"
        });

        // Assert
        result.Status.Should().Be(NewsShowUpdateStatus.Accepted);
        show.Removed.Should().BeFalse();
        report.PublisherSearchTerms.Should().Be("show terms");
        report.PublisherLanguage.Should().Be("fr");
        report.ParentRemoved.Should().BeTrue();
        _deletedSearchIds.Should().Contain(report.Id);
    }

    [Fact(DisplayName =
        "Patching searchTerms or language on a NewsShow under an active NewsOrganisation cascades the show projection " +
        "onto reports carrying the show and keeps ParentRemoved false (#1644).")]
    public async Task patch_search_terms_and_language_cascades_to_show_reports()
    {
        // Arrange
        var org = SeedOrganisation(o => o.Removed = false);
        var show = SeedShow(org);
        var report = SeedReport(org, show);
        report.SetNewsShowProperties(show, org.Removed);

        // Act
        var result = await Patch(show, new global::Api.Models.NewsShowChangeRequest
        {
            SearchTerms = "new show terms",
            Language = "es"
        });

        // Assert
        result.Status.Should().Be(NewsShowUpdateStatus.Accepted);
        report.PublisherSearchTerms.Should().Be("new show terms");
        report.PublisherLanguage.Should().Be("es");
        report.ParentRemoved.Should().BeFalse();
        _savedReports.Should().ContainSingle().Which.Id.Should().Be(report.Id);
    }
}