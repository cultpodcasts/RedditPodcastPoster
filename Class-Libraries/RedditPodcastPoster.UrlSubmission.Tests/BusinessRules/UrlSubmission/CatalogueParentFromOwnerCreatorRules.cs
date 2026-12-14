using System.Linq.Expressions;
using FluentAssertions;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Models.Cosmos;
using RedditPodcastPoster.Models.News;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.Models.TvShows;
using RedditPodcastPoster.Persistence.Abstractions.FileKeys;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.PodcastServices.Abstractions.Models;
using RedditPodcastPoster.UrlSubmission.Languages;
using RedditPodcastPoster.UrlSubmission.Models;
using RedditPodcastPoster.UrlSubmission.Services;
using Xunit;

namespace RedditPodcastPoster.UrlSubmission.Tests.BusinessRules.UrlSubmission;

/// <summary>
/// Creating a news organisation or TV show from an unrecognised owner (staged submissions R2, #1211 / #1682).
/// </summary>
public class CatalogueParentFromOwnerCreatorRules
{
    public enum OwnerPlatform
    {
        Spotify,
        Apple,
        YouTube
    }

    public static TheoryData<OwnerPlatform, CatalogueParentKind> PlatformsAndKinds
    {
        get
        {
            var data = new TheoryData<OwnerPlatform, CatalogueParentKind>();
            foreach (var platform in Enum.GetValues<OwnerPlatform>())
            {
                data.Add(platform, CatalogueParentKind.NewsOrganisation);
                data.Add(platform, CatalogueParentKind.TvShow);
            }

            return data;
        }
    }

    public static TheoryData<OwnerPlatform> Platforms => [OwnerPlatform.Spotify, OwnerPlatform.Apple, OwnerPlatform.YouTube];

    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private readonly List<NewsOrganisation> _organisations = [];
    private readonly List<TvShow> _shows = [];
    private readonly List<NewsShow> _newsShows = [];
    private readonly List<Podcast> _podcasts = [];
    private readonly List<string> _writes = [];

    public CatalogueParentFromOwnerCreatorRules()
    {
        _mocker.GetMock<INewsOrganisationRepository>()
            .Setup(x => x.GetAllBy(It.IsAny<Expression<Func<NewsOrganisation, bool>>>()))
            .Returns((Expression<Func<NewsOrganisation, bool>> predicate) => Yield(_organisations.Where(predicate.Compile())));
        _mocker.GetMock<INewsOrganisationRepository>()
            .Setup(x => x.Save(It.IsAny<NewsOrganisation>()))
            .Callback<NewsOrganisation>(organisation =>
            {
                _writes.Add($"save organisation {organisation.Id}");
                _organisations.Add(organisation);
            })
            .Returns(Task.CompletedTask);
        _mocker.GetMock<ITvShowRepository>()
            .Setup(x => x.GetAllBy(It.IsAny<Expression<Func<TvShow, bool>>>()))
            .Returns((Expression<Func<TvShow, bool>> predicate) => Yield(_shows.Where(predicate.Compile())));
        _mocker.GetMock<ITvShowRepository>()
            .Setup(x => x.Save(It.IsAny<TvShow>()))
            .Callback<TvShow>(show =>
            {
                _writes.Add($"save show {show.Id}");
                _shows.Add(show);
            })
            .Returns(Task.CompletedTask);
        _mocker.GetMock<INewsShowRepository>()
            .Setup(x => x.GetAllBy(It.IsAny<Expression<Func<NewsShow, bool>>>()))
            .Returns((Expression<Func<NewsShow, bool>> predicate) => Yield(_newsShows.Where(predicate.Compile())));
        _mocker.GetMock<INewsOrganisationRepository>()
            .Setup(x => x.GetNewsOrganisation(It.IsAny<Guid>()))
            .ReturnsAsync((Guid id) => _organisations.SingleOrDefault(x => x.Id == id));
        _mocker.GetMock<ITvShowRepository>()
            .Setup(x => x.GetTvShow(It.IsAny<Guid>()))
            .ReturnsAsync((Guid id) => _shows.SingleOrDefault(x => x.Id == id));
        _mocker.GetMock<INewsShowRepository>()
            .Setup(x => x.GetNewsShow(It.IsAny<Guid>()))
            .ReturnsAsync((Guid id) => _newsShows.SingleOrDefault(x => x.Id == id));
        _mocker.GetMock<IPodcastRepository>()
            .Setup(x => x.GetAllBy(It.IsAny<Expression<Func<Podcast, bool>>>()))
            .Returns((Expression<Func<Podcast, bool>> predicate) => Yield(_podcasts.Where(predicate.Compile())));
        _mocker.GetMock<IFileKeyAllocator>()
            .Setup(x => x.Allocate(It.IsAny<FileKeyKind>(), It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string?>()))
            .ReturnsAsync((FileKeyKind kind, string name, Guid id, string? _) =>
            {
                _writes.Add($"allocate {kind} {id}");
                return FileKeyFactory.GetFileKey(kind, name, id);
            });
        _mocker.Use<ICatalogueParentLookup>(_mocker.CreateInstance<CatalogueParentLookup>());
    }

    [Theory(DisplayName =
        "When no podcast or parent holds a Spotify show, Apple podcast or YouTube channel, a new news organisation " +
        "or TV show is saved holding only that owner id, with indexing off and no include-title regex or playlist, " +
        "because a parent created by steering is never auto-indexed (R2d-HARD) and YouTube claims the channel only (R2e).")]
    [MemberData(nameof(PlatformsAndKinds))]
    public async Task new_parent_claims_only_the_owner_with_indexing_off(OwnerPlatform platform, CatalogueParentKind kind)
    {
        // Arrange
        var (url, ids) = Owner(platform);
        OwnerIs(url, ids);
        var request = new CreateParentFromOwnerRequest(url, kind, _fixture.CreateTitle(), ClientOwnerIds: ids);

        // Act
        var result = await Sut().Create(request, new IndexingContext(), Persisting());

        // Assert
        result.Outcome.Should().Be(CreateParentFromOwnerOutcome.Created);
        var saved = SavedParent(kind);
        saved.Name.Should().Be(request.Name);
        saved.FileKey.Should().Be(FileKeyFactory.GetFileKey(FileKeyKindOf(kind), request.Name!, saved.Id));
        var indexing = IndexingOf(saved)!;
        indexing.SpotifyId.Should().Be(ids.SpotifyShowId);
        indexing.AppleId.Should().Be(ids.ApplePodcastId);
        indexing.YouTubeChannelId.Should().Be(ids.YouTubeChannelId);
        indexing.YouTubePlaylistId.Should().BeNull();
        indexing.IndexAllEpisodes.Should().BeFalse();
        indexing.EpisodeIncludeTitleRegex.Should().BeNull();
        indexing.IsAutoIndexed.Should().BeFalse();
        result.Parent!.Parent.Should().BeSameAs(saved);
    }

    [Theory(DisplayName =
        "After a new parent claims an owner, the parent lookup returns it for that owner, so every later episode from " +
        "that Spotify show, Apple podcast or YouTube channel routes to the new parent.")]
    [MemberData(nameof(PlatformsAndKinds))]
    public async Task follow_up_episode_from_the_same_owner_routes_to_the_new_parent(
        OwnerPlatform platform, CatalogueParentKind kind)
    {
        // Arrange
        var (url, ids) = Owner(platform);
        OwnerIs(url, ids);
        await Sut().Create(
            new CreateParentFromOwnerRequest(url, kind, _fixture.CreateTitle()), new IndexingContext(), Persisting());

        // Act
        var routed = await _mocker.Get<ICatalogueParentLookup>().FindByOwner(ids);

        // Assert
        routed.Should().NotBeNull();
        routed!.Kind.Should().Be(kind);
        routed.Parent.Should().BeSameAs(SavedParent(kind));
    }

    [Theory(DisplayName =
        "When the same new parent id is submitted again after the parent was saved, the result is AlreadyCreated with " +
        "that parent and nothing more is allocated or saved, so a retried commit never duplicates the parent.")]
    [MemberData(nameof(PlatformsAndKinds))]
    public async Task retry_with_the_same_parent_id_is_already_created(OwnerPlatform platform, CatalogueParentKind kind)
    {
        // Arrange
        var (url, ids) = Owner(platform);
        OwnerIs(url, ids);
        var request = new CreateParentFromOwnerRequest(url, kind, _fixture.CreateTitle(), ParentId: _fixture.CreateGuid());
        var sut = Sut();
        await sut.Create(request, new IndexingContext(), Persisting());

        // Act
        var retry = await sut.Create(request, new IndexingContext(), Persisting());

        // Assert
        retry.Outcome.Should().Be(CreateParentFromOwnerOutcome.AlreadyCreated);
        retry.Parent!.Parent.Id.Should().Be(request.ParentId!.Value);
        _writes.Should().HaveCount(2);
        SavedParent(kind).Id.Should().Be(request.ParentId!.Value);
    }

    [Theory(DisplayName =
        "When a podcast holds the owner, nothing is created and the result names that podcast, because the link was " +
        "never unrecognised and the curator uses Move to TV show instead (R2b).")]
    [MemberData(nameof(PlatformsAndKinds))]
    public async Task owner_held_by_a_podcast_is_a_conflict(OwnerPlatform platform, CatalogueParentKind kind)
    {
        // Arrange
        var (url, ids) = Owner(platform);
        var podcast = _fixture.CreatePodcast();
        OwnerIs(url, ids);
        HoldByPodcast(ids, podcast);

        // Act
        var result = await Sut().Create(
            new CreateParentFromOwnerRequest(url, kind, _fixture.CreateTitle()), new IndexingContext(), Persisting());

        // Assert
        result.Outcome.Should().Be(CreateParentFromOwnerOutcome.PodcastOwnsOwner);
        result.ConflictPodcastId.Should().Be(podcast.Id);
        _writes.Should().BeEmpty();
    }

    [Theory(DisplayName =
        "When another news organisation or TV show holds the owner, nothing is created and the result names that " +
        "parent, because an owner never gets a second claimant (R2b).")]
    [MemberData(nameof(PlatformsAndKinds))]
    public async Task owner_held_by_another_parent_is_a_conflict(OwnerPlatform platform, CatalogueParentKind kind)
    {
        // Arrange
        var (url, ids) = Owner(platform);
        OwnerIs(url, ids);
        var holderKind = kind == CatalogueParentKind.NewsOrganisation
            ? CatalogueParentKind.TvShow
            : CatalogueParentKind.NewsOrganisation;
        var holder = AddHolder(holderKind, ids);

        // Act
        var result = await Sut().Create(
            new CreateParentFromOwnerRequest(url, kind, _fixture.CreateTitle(), ParentId: _fixture.CreateGuid()),
            new IndexingContext(),
            Persisting());

        // Assert
        result.Outcome.Should().Be(CreateParentFromOwnerOutcome.ParentOwnsOwner);
        result.ConflictParentKind.Should().Be(holderKind);
        result.ConflictParentIds.Should().Equal(holder.Id);
        _writes.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "When a news organisation holds the YouTube channel as an additional channel, creating a parent for that " +
        "channel is a conflict with that news organisation, because additional channels count as a claim (R2b).")]
    public async Task channel_held_as_an_additional_channel_is_a_conflict()
    {
        // Arrange
        var (url, ids) = Owner(OwnerPlatform.YouTube);
        OwnerIs(url, ids);
        var organisation = new NewsOrganisation(_fixture.CreateTitle())
        {
            Indexing = new CatalogueIndexingSource { YouTubeChannelId = _fixture.CreateYouTubeChannelId() },
            AdditionalYouTubeChannels = [AdditionalYouTubeChannel.ChannelWide(ids.YouTubeChannelId!)]
        };
        _organisations.Add(organisation);

        // Act
        var result = await Sut().Create(
            new CreateParentFromOwnerRequest(url, CatalogueParentKind.TvShow, _fixture.CreateTitle()),
            new IndexingContext(),
            Persisting());

        // Assert
        result.Outcome.Should().Be(CreateParentFromOwnerOutcome.ParentOwnsOwner);
        result.ConflictParentIds.Should().Equal(organisation.Id);
        _writes.Should().BeEmpty();
    }

    [Theory(DisplayName =
        "When the client echoes an owner id that differs from the one derived from the link, nothing is created, " +
        "because the server never trusts client-supplied ids (R2a).")]
    [MemberData(nameof(Platforms))]
    public async Task echoed_owner_id_that_differs_is_a_mismatch(OwnerPlatform platform)
    {
        // Arrange
        var (url, ids) = Owner(platform);
        var (_, other) = Owner(platform);
        OwnerIs(url, ids);

        // Act
        var result = await Sut().Create(
            new CreateParentFromOwnerRequest(
                url, CatalogueParentKind.NewsOrganisation, _fixture.CreateTitle(), ClientOwnerIds: other),
            new IndexingContext(),
            Persisting());

        // Assert
        result.Outcome.Should().Be(CreateParentFromOwnerOutcome.OwnerMismatch);
        _writes.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "When the link has no Spotify show, Apple podcast or YouTube channel to claim, nothing is created.")]
    public async Task link_without_an_owner_creates_nothing()
    {
        // Arrange
        var url = new Uri($"https://example.test/{_fixture.CreateYouTubeId()}");
        OwnerIs(url, EpisodeUrlOwnerIds.None);

        // Act
        var result = await Sut().Create(
            new CreateParentFromOwnerRequest(url, CatalogueParentKind.TvShow, _fixture.CreateTitle()),
            new IndexingContext(),
            Persisting());

        // Assert
        result.Outcome.Should().Be(CreateParentFromOwnerOutcome.NoOwner);
        _writes.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "When no name is given, a YouTube link's channel title names the new parent, and with no title either " +
        "nothing is created.")]
    public async Task blank_name_falls_back_to_the_channel_title()
    {
        // Arrange
        var (url, ids) = Owner(OwnerPlatform.YouTube);
        OwnerIs(url, ids);
        var (spotifyUrl, spotifyIds) = Owner(OwnerPlatform.Spotify);
        OwnerIs(spotifyUrl, spotifyIds);
        var sut = Sut();

        // Act
        var named = await sut.Create(
            new CreateParentFromOwnerRequest(url, CatalogueParentKind.NewsOrganisation, "  "),
            new IndexingContext(),
            Persisting());
        var unnamed = await sut.Create(
            new CreateParentFromOwnerRequest(spotifyUrl, CatalogueParentKind.NewsOrganisation, null),
            new IndexingContext(),
            Persisting());

        // Assert
        named.Outcome.Should().Be(CreateParentFromOwnerOutcome.Created);
        _organisations.Should().ContainSingle().Which.Name.Should().Be(ids.YouTubeChannelTitle);
        unnamed.Outcome.Should().Be(CreateParentFromOwnerOutcome.NameRequired);
    }

    [Fact(DisplayName =
        "When a news organisation or TV show already has the name, ignoring case, nothing is created and the result " +
        "names it, because a second parent with the same name would make name lookups ambiguous.")]
    public async Task name_already_used_by_a_parent_is_a_conflict()
    {
        // Arrange
        var (url, ids) = Owner(OwnerPlatform.Spotify);
        OwnerIs(url, ids);
        var existing = new TvShow(_fixture.CreateTitle());
        _shows.Add(existing);

        // Act
        var result = await Sut().Create(
            new CreateParentFromOwnerRequest(url, CatalogueParentKind.NewsOrganisation, existing.Name.ToUpperInvariant()),
            new IndexingContext(),
            Persisting());

        // Assert
        result.Outcome.Should().Be(CreateParentFromOwnerOutcome.NameTaken);
        result.ConflictParentKind.Should().Be(CatalogueParentKind.TvShow);
        result.ConflictParentIds.Should().Equal(existing.Id);
        _writes.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "A news show cannot be created from an owner, because only a news organisation or TV show is steered to.")]
    public async Task news_show_kind_is_unsupported()
    {
        // Arrange
        var (url, ids) = Owner(OwnerPlatform.Apple);
        OwnerIs(url, ids);

        // Act
        var result = await Sut().Create(
            new CreateParentFromOwnerRequest(url, CatalogueParentKind.NewsShow, _fixture.CreateTitle()),
            new IndexingContext(),
            Persisting());

        // Assert
        result.Outcome.Should().Be(CreateParentFromOwnerOutcome.UnsupportedKind);
        _writes.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "When the language gate asks a question, nothing is allocated or saved and the prompt is returned, " +
        "because the gate runs before a new parent is written.")]
    public async Task language_hold_writes_nothing()
    {
        // Arrange
        var (url, ids) = Owner(OwnerPlatform.Spotify);
        OwnerIs(url, ids);
        var prompt = new CatalogueLanguageHold(_fixture.CreateTitle(), _fixture.CreateTitle(), []);
        _mocker.GetMock<ICatalogueLanguageGate>()
            .Setup(x => x.Evaluate(
                It.IsAny<CatalogueLanguageTexts>(), true, It.IsAny<SubmitOptions>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(CatalogueLanguageAdmission.NeedsPrompt(prompt));

        // Act
        var result = await Sut().Create(
            new CreateParentFromOwnerRequest(url, CatalogueParentKind.NewsOrganisation, _fixture.CreateTitle()),
            new IndexingContext(),
            Persisting() with { EnforceLanguageGate = true });

        // Assert
        result.Outcome.Should().Be(CreateParentFromOwnerOutcome.LanguageHold);
        result.LanguageHold.Should().Be(prompt);
        _writes.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "When the language gate admits a language, it reads the parent name with the item's title and description, " +
        "and the new parent is saved with that language and reports that it set the default.")]
    public async Task admitted_language_is_stored_on_the_new_parent()
    {
        // Arrange
        var (url, ids) = Owner(OwnerPlatform.Apple);
        OwnerIs(url, ids);
        var language = _fixture.CreateTitle();
        CatalogueLanguageTexts? read = null;
        _mocker.GetMock<ICatalogueLanguageGate>()
            .Setup(x => x.Evaluate(
                It.IsAny<CatalogueLanguageTexts>(), true, It.IsAny<SubmitOptions>(), It.IsAny<CancellationToken>()))
            .Callback<CatalogueLanguageTexts, bool, SubmitOptions, CancellationToken>((texts, _, _, _) => read = texts)
            .ReturnsAsync(CatalogueLanguageAdmission.Proceed(language, setsDefault: true));
        var request = new CreateParentFromOwnerRequest(
            url, CatalogueParentKind.TvShow, _fixture.CreateTitle(),
            ChildTitle: _fixture.CreateTitle(), ChildDescription: _fixture.CreateTitle());

        // Act
        var result = await Sut().Create(request, new IndexingContext(), Persisting() with { EnforceLanguageGate = true });

        // Assert
        SavedParent(CatalogueParentKind.TvShow).Language.Should().Be(language);
        result.DefaultLanguageFromDetection.Should().BeTrue();
        read!.Fields.Single(x => x.Key == "parentTitle").Text.Should().Be(request.Name);
        read.Fields.Single(x => x.Key == "episodeTitle").Text.Should().Be(request.ChildTitle);
        read.Fields.Single(x => x.Key == "episodeDescription").Text.Should().Be(request.ChildDescription);
    }

    [Fact(DisplayName =
        "When the curator cancels the language prompt, nothing is written and the owner is not even looked up.")]
    public async Task language_cancel_writes_nothing()
    {
        // Arrange
        var (url, _) = Owner(OwnerPlatform.Spotify);

        // Act
        var result = await Sut().Create(
            new CreateParentFromOwnerRequest(url, CatalogueParentKind.NewsOrganisation, _fixture.CreateTitle()),
            new IndexingContext(),
            Persisting() with { LanguageChoice = CatalogueLanguageChoice.Cancel });

        // Assert
        result.Outcome.Should().Be(CreateParentFromOwnerOutcome.Cancelled);
        _writes.Should().BeEmpty();
        _mocker.GetMock<IPodcastService>().VerifyNoOtherCalls();
    }

    [Fact(DisplayName =
        "When the language gate is not enforced, it is not consulted and the new parent is saved with no language, " +
        "as for every other submit path.")]
    public async Task language_gate_is_skipped_when_not_enforced()
    {
        // Arrange
        var (url, ids) = Owner(OwnerPlatform.Spotify);
        OwnerIs(url, ids);

        // Act
        await Sut().Create(
            new CreateParentFromOwnerRequest(url, CatalogueParentKind.NewsOrganisation, _fixture.CreateTitle()),
            new IndexingContext(),
            Persisting());

        // Assert
        _mocker.GetMock<ICatalogueLanguageGate>().VerifyNoOtherCalls();
        SavedParent(CatalogueParentKind.NewsOrganisation).Language.Should().BeNull();
    }

    [Theory(DisplayName =
        "The new parent's file key is allocated just before it is saved, from its name and id, because the key is " +
        "claimed only when the parent is actually written.")]
    [MemberData(nameof(PlatformsAndKinds))]
    public async Task file_key_is_allocated_immediately_before_the_save(OwnerPlatform platform, CatalogueParentKind kind)
    {
        // Arrange
        var (url, ids) = Owner(platform);
        OwnerIs(url, ids);

        // Act
        await Sut().Create(
            new CreateParentFromOwnerRequest(url, kind, _fixture.CreateTitle()), new IndexingContext(), Persisting());

        // Assert
        var id = SavedParent(kind).Id;
        var save = kind == CatalogueParentKind.NewsOrganisation ? $"save organisation {id}" : $"save show {id}";
        _writes.Should().Equal($"allocate {FileKeyKindOf(kind)} {id}", save);
    }

    [Theory(DisplayName =
        "With persistence off, the checks all run and the parent that would be saved is returned, but no file key is " +
        "allocated and nothing is written.")]
    [MemberData(nameof(PlatformsAndKinds))]
    public async Task dry_run_returns_the_parent_without_writing(OwnerPlatform platform, CatalogueParentKind kind)
    {
        // Arrange
        var (url, ids) = Owner(platform);
        OwnerIs(url, ids);

        // Act
        var result = await Sut().Create(
            new CreateParentFromOwnerRequest(url, kind, _fixture.CreateTitle()),
            new IndexingContext(),
            Persisting() with { PersistToDatabase = false });

        // Assert
        result.Outcome.Should().Be(CreateParentFromOwnerOutcome.Created);
        result.Parent!.Kind.Should().Be(kind);
        IndexingOf(result.Parent.Parent)!.IsAutoIndexed.Should().BeFalse();
        _writes.Should().BeEmpty();
    }

    [Theory(DisplayName =
        "A new parent stores no datetime of its own: nothing is stamped at creation, so no local time can be saved.")]
    [MemberData(nameof(PlatformsAndKinds))]
    public async Task new_parent_stores_no_datetime(OwnerPlatform platform, CatalogueParentKind kind)
    {
        // Arrange
        var (url, ids) = Owner(platform);
        OwnerIs(url, ids);

        // Act
        await Sut().Create(
            new CreateParentFromOwnerRequest(url, kind, _fixture.CreateTitle()), new IndexingContext(), Persisting());

        // Assert
        var saved = SavedParent(kind);
        saved.LatestReleased.Should().BeNull();
        saved.LastIndexed.Should().BeNull();
    }

    [Fact(DisplayName =
        "A new news organisation gets the same creation defaults as one a submit creates (short checks bypassed, " +
        "promoted as hero), and a new TV show gets none.")]
    public async Task creation_defaults_match_the_submit_path()
    {
        // Arrange
        var (organisationUrl, organisationIds) = Owner(OwnerPlatform.Spotify);
        OwnerIs(organisationUrl, organisationIds);
        var (showUrl, showIds) = Owner(OwnerPlatform.Apple);
        OwnerIs(showUrl, showIds);
        var sut = Sut();

        // Act
        await sut.Create(
            new CreateParentFromOwnerRequest(organisationUrl, CatalogueParentKind.NewsOrganisation, _fixture.CreateTitle()),
            new IndexingContext(),
            Persisting());
        await sut.Create(
            new CreateParentFromOwnerRequest(showUrl, CatalogueParentKind.TvShow, _fixture.CreateTitle()),
            new IndexingContext(),
            Persisting());

        // Assert
        var organisationIndexing = _organisations.Single().Indexing!;
        organisationIndexing.BypassShortEpisodeChecking.Should().BeTrue();
        organisationIndexing.AlwaysPromoteAsHero.Should().BeTrue();
        var showIndexing = _shows.Single().Indexing!;
        showIndexing.BypassShortEpisodeChecking.Should().BeNull();
        showIndexing.AlwaysPromoteAsHero.Should().BeNull();
    }

    [Theory(DisplayName =
        "When a removed news organisation or TV show holds the owner, nothing is created and the result names it, " +
        "because a removed parent still owns its owner id and a submit for it is refused as removed.")]
    [MemberData(nameof(PlatformsAndKinds))]
    public async Task owner_held_by_a_removed_parent_is_a_conflict(OwnerPlatform platform, CatalogueParentKind kind)
    {
        // Arrange
        var (url, ids) = Owner(platform);
        OwnerIs(url, ids);
        var holder = AddHolder(kind, ids);
        holder.Removed = true;

        // Act
        var result = await Sut().Create(
            new CreateParentFromOwnerRequest(url, kind, _fixture.CreateTitle()), new IndexingContext(), Persisting());

        // Assert
        result.Outcome.Should().Be(CreateParentFromOwnerOutcome.ParentOwnsOwner);
        result.ConflictParentIds.Should().Equal(holder.Id);
        _writes.Should().BeEmpty();
    }

    [Theory(DisplayName =
        "When a removed podcast holds the owner, nothing is created and the result names that podcast, because a " +
        "removed podcast still owns its show and the curator moves it instead.")]
    [MemberData(nameof(Platforms))]
    public async Task owner_held_by_a_removed_podcast_is_a_conflict(OwnerPlatform platform)
    {
        // Arrange
        var (url, ids) = Owner(platform);
        OwnerIs(url, ids);
        var podcast = HoldByPodcast(ids, removed: true);

        // Act
        var result = await Sut().Create(
            new CreateParentFromOwnerRequest(url, CatalogueParentKind.NewsOrganisation, _fixture.CreateTitle()),
            new IndexingContext(),
            Persisting());

        // Assert
        result.Outcome.Should().Be(CreateParentFromOwnerOutcome.PodcastOwnsOwner);
        result.ConflictPodcastId.Should().Be(podcast.Id);
        _writes.Should().BeEmpty();
    }

    [Theory(DisplayName =
        "When two live podcasts share the owner and neither indexes all episodes, nothing is created and both are " +
        "named, because the routing winner is empty there but the show is plainly held.")]
    [MemberData(nameof(Platforms))]
    public async Task owner_held_by_two_live_podcasts_is_a_conflict(OwnerPlatform platform)
    {
        // Arrange
        var (url, ids) = Owner(platform);
        OwnerIs(url, ids);
        var first = HoldByPodcast(ids);
        var second = HoldByPodcast(ids);

        // Act
        var result = await Sut().Create(
            new CreateParentFromOwnerRequest(url, CatalogueParentKind.TvShow, _fixture.CreateTitle()),
            new IndexingContext(),
            Persisting());

        // Assert
        result.Outcome.Should().Be(CreateParentFromOwnerOutcome.PodcastOwnsOwner);
        result.ConflictPodcastId.Should().BeNull();
        result.ConflictPodcastIds.Should().BeEquivalentTo([first.Id, second.Id]);
        _writes.Should().BeEmpty();
    }

    [Theory(DisplayName =
        "When two removed podcasts share the owner, nothing is created and both are named, because removed " +
        "podcasts never stop counting as holders.")]
    [MemberData(nameof(Platforms))]
    public async Task owner_held_by_two_removed_podcasts_is_a_conflict(OwnerPlatform platform)
    {
        // Arrange
        var (url, ids) = Owner(platform);
        OwnerIs(url, ids);
        var first = HoldByPodcast(ids, removed: true);
        var second = HoldByPodcast(ids, removed: true);

        // Act
        var result = await Sut().Create(
            new CreateParentFromOwnerRequest(url, CatalogueParentKind.NewsOrganisation, _fixture.CreateTitle()),
            new IndexingContext(),
            Persisting());

        // Assert
        result.Outcome.Should().Be(CreateParentFromOwnerOutcome.PodcastOwnsOwner);
        result.ConflictPodcastIds.Should().BeEquivalentTo([first.Id, second.Id]);
        _writes.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "When a podcast holds the YouTube channel as an additional channel, nothing is created and the result names " +
        "that podcast, because additional channels count as a claim.")]
    public async Task channel_held_by_a_podcast_as_an_additional_channel_is_a_conflict()
    {
        // Arrange
        var (url, ids) = Owner(OwnerPlatform.YouTube);
        OwnerIs(url, ids);
        var podcast = _fixture.CreatePodcast();
        podcast.AdditionalYouTubeChannels = [AdditionalYouTubeChannel.ChannelWide(ids.YouTubeChannelId!)];
        _podcasts.Add(podcast);

        // Act
        var result = await Sut().Create(
            new CreateParentFromOwnerRequest(url, CatalogueParentKind.TvShow, _fixture.CreateTitle()),
            new IndexingContext(),
            Persisting());

        // Assert
        result.Outcome.Should().Be(CreateParentFromOwnerOutcome.PodcastOwnsOwner);
        result.ConflictPodcastId.Should().Be(podcast.Id);
        _writes.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "A news show that holds the owner is a conflict naming it, because news shows claim owner ids like any parent.")]
    public async Task owner_held_by_a_news_show_is_a_conflict()
    {
        // Arrange
        var (url, ids) = Owner(OwnerPlatform.Spotify);
        OwnerIs(url, ids);
        var organisation = new NewsOrganisation(_fixture.CreateTitle());
        _organisations.Add(organisation);
        var newsShow = new NewsShow(_fixture.CreateTitle())
        {
            NewsOrganisationId = organisation.Id,
            NewsOrganisationName = organisation.Name,
            Indexing = new CatalogueIndexingSource { SpotifyId = ids.SpotifyShowId }
        };
        _newsShows.Add(newsShow);

        // Act
        var result = await Sut().Create(
            new CreateParentFromOwnerRequest(url, CatalogueParentKind.NewsOrganisation, _fixture.CreateTitle()),
            new IndexingContext(),
            Persisting());

        // Assert
        result.Outcome.Should().Be(CreateParentFromOwnerOutcome.ParentOwnsOwner);
        result.ConflictParentKind.Should().Be(CatalogueParentKind.NewsShow);
        result.ConflictParentIds.Should().Equal(newsShow.Id);
        _writes.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "A parent that is playlist-scoped on the YouTube channel still holds it, so creating a parent for that " +
        "channel is a conflict naming it.")]
    public async Task channel_held_by_a_playlist_scoped_parent_is_a_conflict()
    {
        // Arrange
        var (url, ids) = Owner(OwnerPlatform.YouTube);
        OwnerIs(url, ids);
        var organisation = new NewsOrganisation(_fixture.CreateTitle())
        {
            Indexing = new CatalogueIndexingSource
            {
                YouTubeChannelId = ids.YouTubeChannelId,
                YouTubePlaylistId = _fixture.CreateYouTubeId()
            }
        };
        _organisations.Add(organisation);

        // Act
        var result = await Sut().Create(
            new CreateParentFromOwnerRequest(url, CatalogueParentKind.TvShow, _fixture.CreateTitle()),
            new IndexingContext(),
            Persisting());

        // Assert
        result.Outcome.Should().Be(CreateParentFromOwnerOutcome.ParentOwnsOwner);
        result.ConflictParentIds.Should().Equal(organisation.Id);
        _writes.Should().BeEmpty();
    }

    [Theory(DisplayName =
        "When several parents hold the owner, nothing is created and all of them are named, because an ambiguous " +
        "holder is still a conflict and never an exception.")]
    [MemberData(nameof(Platforms))]
    public async Task owner_held_by_several_parents_is_a_conflict_naming_all(OwnerPlatform platform)
    {
        // Arrange
        var (url, ids) = Owner(platform);
        OwnerIs(url, ids);
        var organisation = AddHolder(CatalogueParentKind.NewsOrganisation, ids);
        var show = AddHolder(CatalogueParentKind.TvShow, ids);

        // Act
        var result = await Sut().Create(
            new CreateParentFromOwnerRequest(url, CatalogueParentKind.NewsOrganisation, _fixture.CreateTitle()),
            new IndexingContext(),
            Persisting());

        // Assert
        result.Outcome.Should().Be(CreateParentFromOwnerOutcome.ParentOwnsOwner);
        result.ConflictParentIds.Should().BeEquivalentTo([organisation.Id, show.Id]);
        _writes.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "When several parents already share the name, nothing is created and all of them are named, because an " +
        "ambiguous name is still a name conflict and never an exception.")]
    public async Task several_parents_with_the_name_is_a_conflict_naming_all()
    {
        // Arrange
        var (url, ids) = Owner(OwnerPlatform.Apple);
        OwnerIs(url, ids);
        var name = _fixture.CreateTitle();
        var first = new NewsOrganisation(name);
        var second = new NewsOrganisation(name);
        _organisations.AddRange([first, second]);

        // Act
        var result = await Sut().Create(
            new CreateParentFromOwnerRequest(url, CatalogueParentKind.TvShow, name),
            new IndexingContext(),
            Persisting());

        // Assert
        result.Outcome.Should().Be(CreateParentFromOwnerOutcome.NameTaken);
        result.ConflictParentIds.Should().BeEquivalentTo([first.Id, second.Id]);
        _writes.Should().BeEmpty();
    }

    [Theory(DisplayName =
        "When the requested parent id already belongs to a parent that does not hold the owner, whatever its kind, " +
        "nothing is written and that parent is left exactly as it was, because the save is an upsert and an id " +
        "must never overwrite another parent.")]
    [InlineData(CatalogueParentKind.NewsOrganisation, CatalogueParentKind.NewsOrganisation)]
    [InlineData(CatalogueParentKind.NewsOrganisation, CatalogueParentKind.TvShow)]
    [InlineData(CatalogueParentKind.TvShow, CatalogueParentKind.NewsOrganisation)]
    [InlineData(CatalogueParentKind.TvShow, CatalogueParentKind.TvShow)]
    [InlineData(CatalogueParentKind.NewsOrganisation, CatalogueParentKind.NewsShow)]
    [InlineData(CatalogueParentKind.TvShow, CatalogueParentKind.NewsShow)]
    public async Task parent_id_of_an_unrelated_parent_is_never_overwritten(
        CatalogueParentKind requestedKind, CatalogueParentKind existingKind)
    {
        // Arrange
        var (url, ids) = Owner(OwnerPlatform.Spotify);
        OwnerIs(url, ids);
        var existingName = _fixture.CreateTitle();
        var existingId = AddUnrelatedParent(existingKind, existingName);

        // Act
        var result = await Sut().Create(
            new CreateParentFromOwnerRequest(url, requestedKind, _fixture.CreateTitle(), ParentId: existingId),
            new IndexingContext(),
            Persisting());

        // Assert
        result.Outcome.Should().Be(CreateParentFromOwnerOutcome.ParentIdTaken);
        result.ConflictParentKind.Should().Be(existingKind);
        result.ConflictParentIds.Should().Equal(existingId);
        _writes.Should().BeEmpty();
        _organisations.Concat<Publisher>(_shows).Concat(_newsShows).Should().ContainSingle()
            .Which.Name.Should().Be(existingName);
    }

    [Fact(DisplayName =
        "When a first attempt saved the parent, a curator then released its owner claim, and the commit is retried " +
        "with the same parent id, the edited parent is not replaced and the retry reports the id as taken.")]
    public async Task retry_after_a_curator_released_the_owner_does_not_overwrite_the_parent()
    {
        // Arrange
        var (url, ids) = Owner(OwnerPlatform.YouTube);
        OwnerIs(url, ids);
        var request = new CreateParentFromOwnerRequest(
            url, CatalogueParentKind.NewsOrganisation, _fixture.CreateTitle(), ParentId: _fixture.CreateGuid());
        var sut = Sut();
        await sut.Create(request, new IndexingContext(), Persisting());
        var created = _organisations.Single();
        var curatorName = _fixture.CreateTitle();
        created.Name = curatorName;
        created.Indexing!.YouTubeChannelId = null;
        _writes.Clear();

        // Act
        var retry = await sut.Create(request, new IndexingContext(), Persisting());

        // Assert
        retry.Outcome.Should().Be(CreateParentFromOwnerOutcome.ParentIdTaken);
        _writes.Should().BeEmpty();
        _organisations.Should().ContainSingle().Which.Should().BeSameAs(created).And.Subject.As<NewsOrganisation>()
            .Name.Should().Be(curatorName);
    }

    [Fact(DisplayName =
        "When the parent that holds the owner has the requested id but another kind, the id is reported taken and " +
        "nothing is written, because the id belongs to a parent of a different kind.")]
    public async Task parent_id_held_by_the_owner_holder_of_another_kind_is_taken()
    {
        // Arrange
        var (url, ids) = Owner(OwnerPlatform.Apple);
        OwnerIs(url, ids);
        var holder = AddHolder(CatalogueParentKind.TvShow, ids);

        // Act
        var result = await Sut().Create(
            new CreateParentFromOwnerRequest(
                url, CatalogueParentKind.NewsOrganisation, _fixture.CreateTitle(), ParentId: holder.Id),
            new IndexingContext(),
            Persisting());

        // Assert
        result.Outcome.Should().Be(CreateParentFromOwnerOutcome.ParentIdTaken);
        result.ConflictParentKind.Should().Be(CatalogueParentKind.TvShow);
        _writes.Should().BeEmpty();
    }

    [Theory(DisplayName =
        "With a language probe, every check runs and the parent that would be saved is returned, but no file key is " +
        "allocated and nothing is written, the same as with persistence off.")]
    [MemberData(nameof(PlatformsAndKinds))]
    public async Task language_probe_writes_nothing(OwnerPlatform platform, CatalogueParentKind kind)
    {
        // Arrange
        var (url, ids) = Owner(platform);
        OwnerIs(url, ids);
        _mocker.GetMock<ICatalogueLanguageGate>()
            .Setup(x => x.Evaluate(
                It.IsAny<CatalogueLanguageTexts>(), true, It.IsAny<SubmitOptions>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(CatalogueLanguageAdmission.Proceed());

        // Act
        var result = await Sut().Create(
            new CreateParentFromOwnerRequest(url, kind, _fixture.CreateTitle()),
            new IndexingContext(),
            Persisting() with { LanguageProbe = true, EnforceLanguageGate = true });

        // Assert
        result.Outcome.Should().Be(CreateParentFromOwnerOutcome.Created);
        result.Parent!.Kind.Should().Be(kind);
        _writes.Should().BeEmpty();
    }

    private Mock<ICatalogueParentNameGuard> NameGuard(CatalogueParentNameCheck check)
    {
        var guard = _mocker.GetMock<ICatalogueParentNameGuard>();
        guard.Setup(x => x.Check(It.IsAny<CatalogueCreationKind>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(check);
        return guard;
    }

    private static CatalogueCreationKind CreationKind(CatalogueParentKind kind) =>
        kind == CatalogueParentKind.NewsOrganisation ? CatalogueCreationKind.NewsOrganisation : CatalogueCreationKind.TvShow;

    [Theory(DisplayName =
        "When the new parent's name is a live redirect source, nothing is allocated or saved and the result is " +
        "RedirectConflict carrying the blocking key and target, because the new parent's URLs would be redirected " +
        "to another item (#1792).")]
    [MemberData(nameof(PlatformsAndKinds))]
    public async Task name_that_is_a_live_redirect_source_is_refused_and_writes_nothing(
        OwnerPlatform platform, CatalogueParentKind kind)
    {
        // Arrange
        var (url, ids) = Owner(platform);
        OwnerIs(url, ids);
        var name = _fixture.CreateTitle();
        var guard = NameGuard(new CatalogueParentNameCheck(
            CatalogueParentNameOutcome.Blocked, "blocked by a rename", "x/old", "new-target"));

        // Act
        var result = await Sut().Create(
            new CreateParentFromOwnerRequest(url, kind, name, ClientOwnerIds: ids), new IndexingContext(), Persisting());

        // Assert
        result.Outcome.Should().Be(CreateParentFromOwnerOutcome.RedirectConflict);
        result.Succeeded.Should().BeFalse();
        result.RedirectRefusal!.Message.Should().Be("blocked by a rename");
        result.RedirectRefusal.RedirectKey.Should().Be("x/old");
        result.RedirectRefusal.RedirectTarget.Should().Be("new-target");
        result.RedirectRefusal.IsRetryable.Should().BeFalse();
        _writes.Should().BeEmpty();
        guard.Verify(x => x.Check(CreationKind(kind), name, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Theory(DisplayName =
        "When the redirect store cannot be read, no parent is created and the result is the retryable " +
        "RedirectCheckUnavailable, with nothing allocated or saved (#1792).")]
    [MemberData(nameof(PlatformsAndKinds))]
    public async Task unreadable_redirect_store_is_refused_as_retryable_and_writes_nothing(
        OwnerPlatform platform, CatalogueParentKind kind)
    {
        // Arrange
        var (url, ids) = Owner(platform);
        OwnerIs(url, ids);
        NameGuard(new CatalogueParentNameCheck(CatalogueParentNameOutcome.Unavailable, "retry shortly"));

        // Act
        var result = await Sut().Create(
            new CreateParentFromOwnerRequest(url, kind, _fixture.CreateTitle()), new IndexingContext(), Persisting());

        // Assert
        result.Outcome.Should().Be(CreateParentFromOwnerOutcome.RedirectCheckUnavailable);
        result.RedirectRefusal!.IsRetryable.Should().BeTrue();
        _writes.Should().BeEmpty();
    }

    [Theory(DisplayName =
        "A dry run (nothing persisted) still reports a redirect-source name as RedirectConflict, because every check " +
        "runs before the persist decision (#1792).")]
    [MemberData(nameof(PlatformsAndKinds))]
    public async Task dry_run_still_reports_a_redirect_conflict(OwnerPlatform platform, CatalogueParentKind kind)
    {
        // Arrange
        var (url, ids) = Owner(platform);
        OwnerIs(url, ids);
        NameGuard(new CatalogueParentNameCheck(CatalogueParentNameOutcome.Blocked, "blocked"));

        // Act
        var result = await Sut().Create(
            new CreateParentFromOwnerRequest(url, kind, _fixture.CreateTitle()),
            new IndexingContext(),
            new SubmitOptions(null, MatchOtherServices: false, PersistToDatabase: false));

        // Assert
        result.Outcome.Should().Be(CreateParentFromOwnerOutcome.RedirectConflict);
        _writes.Should().BeEmpty();
    }

    [Theory(DisplayName =
        "A retry of a create that already saved the parent (same parent id) is AlreadyCreated without asking the " +
        "redirect guard, even when the guard would now block the name, because a resume never reads the redirect store (#1792).")]
    [MemberData(nameof(PlatformsAndKinds))]
    public async Task resume_onto_an_existing_parent_never_consults_the_guard(
        OwnerPlatform platform, CatalogueParentKind kind)
    {
        // Arrange
        var (url, ids) = Owner(platform);
        OwnerIs(url, ids);
        var request = new CreateParentFromOwnerRequest(url, kind, _fixture.CreateTitle(), ParentId: _fixture.CreateGuid());
        var sut = Sut();
        await sut.Create(request, new IndexingContext(), Persisting());
        var guard = NameGuard(new CatalogueParentNameCheck(CatalogueParentNameOutcome.Blocked, "blocked"));
        guard.Invocations.Clear(); // only calls after the first create count

        // Act
        var retry = await sut.Create(request, new IndexingContext(), Persisting());

        // Assert
        retry.Outcome.Should().Be(CreateParentFromOwnerOutcome.AlreadyCreated);
        guard.Verify(
            x => x.Check(It.IsAny<CatalogueCreationKind>(), It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact(DisplayName =
        "When a parent already has the name (NameTaken) the redirect guard is not asked, so an existing-name conflict " +
        "is reported before the redirect store is read (#1792).")]
    public async Task name_taken_is_reported_before_the_guard_is_consulted()
    {
        // Arrange
        var (url, ids) = Owner(OwnerPlatform.Spotify);
        OwnerIs(url, ids);
        var existing = new TvShow(_fixture.CreateTitle());
        _shows.Add(existing);
        var guard = NameGuard(new CatalogueParentNameCheck(CatalogueParentNameOutcome.Blocked, "blocked"));

        // Act
        var result = await Sut().Create(
            new CreateParentFromOwnerRequest(url, CatalogueParentKind.NewsOrganisation, existing.Name),
            new IndexingContext(),
            Persisting());

        // Assert
        result.Outcome.Should().Be(CreateParentFromOwnerOutcome.NameTaken);
        guard.Verify(
            x => x.Check(It.IsAny<CatalogueCreationKind>(), It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Theory(DisplayName =
        "A new organisation or TV show whose name is a live redirect source is refused before the language gate is evaluated, so a curator is never prompted for a language and only then refused (#1792).")]
    [MemberData(nameof(PlatformsAndKinds))]
    public async Task blocked_name_never_reaches_the_language_gate(OwnerPlatform platform, CatalogueParentKind kind)
    {
        // Arrange
        var (url, ids) = Owner(platform);
        OwnerIs(url, ids);
        NameGuard(new CatalogueParentNameCheck(CatalogueParentNameOutcome.Blocked, "blocked"));
        var gate = _mocker.GetMock<ICatalogueLanguageGate>();

        // Act
        var result = await Sut().Create(
            new CreateParentFromOwnerRequest(url, kind, _fixture.CreateTitle()),
            new IndexingContext(),
            Persisting() with { EnforceLanguageGate = true });

        // Assert
        result.Outcome.Should().Be(CreateParentFromOwnerOutcome.RedirectConflict);
        gate.Invocations.Should().BeEmpty();
        _writes.Should().BeEmpty();
    }

    [Theory(DisplayName =
        "When the create is cancelled before the redirect check, the create throws OperationCanceledException and " +
        "nothing is allocated or saved (the Api reports Failed) (#1792).")]
    [MemberData(nameof(PlatformsAndKinds))]
    public async Task cancellation_before_the_redirect_check_writes_nothing(
        OwnerPlatform platform, CatalogueParentKind kind)
    {
        // Arrange
        var (url, ids) = Owner(platform);
        OwnerIs(url, ids);
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        var sut = Sut();

        // Act
        var act = () => sut.Create(
            new CreateParentFromOwnerRequest(url, kind, _fixture.CreateTitle()),
            new IndexingContext(),
            Persisting(),
            cts.Token);

        // Assert
        await act.Should().ThrowAsync<OperationCanceledException>();
        _writes.Should().BeEmpty();
    }

    [Theory(DisplayName =
        "With the default no-op guard (a host without the redirect store) a new parent is created exactly as before, " +
        "so those hosts run unchanged (#1792).")]
    [MemberData(nameof(PlatformsAndKinds))]
    public async Task default_guard_never_blocks_a_create(OwnerPlatform platform, CatalogueParentKind kind)
    {
        // Arrange
        var (url, ids) = Owner(platform);
        OwnerIs(url, ids);
        _mocker.Use<ICatalogueParentNameGuard>(new NoOpCatalogueParentNameGuard());

        // Act
        var result = await Sut().Create(
            new CreateParentFromOwnerRequest(url, kind, _fixture.CreateTitle()), new IndexingContext(), Persisting());

        // Assert
        result.Outcome.Should().Be(CreateParentFromOwnerOutcome.Created);
        result.RedirectRefusal.Should().BeNull();
    }

    private CatalogueParentFromOwnerCreator Sut() => _mocker.CreateInstance<CatalogueParentFromOwnerCreator>();

    private static SubmitOptions Persisting() => new(null, MatchOtherServices: false, PersistToDatabase: true);

    private (Uri Url, EpisodeUrlOwnerIds Ids) Owner(OwnerPlatform platform)
    {
        switch (platform)
        {
            case OwnerPlatform.Spotify:
                var showId = _fixture.CreateSpotifyId();
                return (
                    new Uri($"https://open.spotify.com/episode/{_fixture.CreateSpotifyId()}"),
                    new EpisodeUrlOwnerIds(SpotifyShowId: showId));
            case OwnerPlatform.Apple:
                var podcastId = _fixture.CreateAppleId();
                return (
                    new Uri($"https://podcasts.apple.com/gb/podcast/{_fixture.CreateYouTubeId()}/id{podcastId}?i={_fixture.CreateAppleId()}"),
                    new EpisodeUrlOwnerIds(ApplePodcastId: podcastId));
            default:
                return (
                    new Uri($"https://www.youtube.com/watch?v={_fixture.CreateYouTubeId()}"),
                    new EpisodeUrlOwnerIds(
                        YouTubeChannelId: _fixture.CreateYouTubeChannelId(),
                        YouTubeChannelTitle: _fixture.CreateTitle()));
        }
    }

    private void OwnerIs(Uri url, EpisodeUrlOwnerIds ids) =>
        _mocker.GetMock<IPodcastService>()
            .Setup(x => x.GetOwnerIds(url, It.IsAny<IndexingContext>()))
            .ReturnsAsync(ids);

    /// <summary>A stored podcast that holds the owner the way the real podcast holds it (live unless removed).</summary>
    private Podcast HoldByPodcast(EpisodeUrlOwnerIds ids, Podcast? podcast = null, bool removed = false)
    {
        podcast ??= _fixture.CreatePodcast();
        podcast.SpotifyId = ids.SpotifyShowId ?? string.Empty;
        podcast.AppleId = ids.ApplePodcastId;
        podcast.YouTubeChannelId = ids.YouTubeChannelId ?? string.Empty;
        podcast.IndexAllEpisodes = false;
        podcast.Removed = removed ? true : null;
        _podcasts.Add(podcast);
        return podcast;
    }

    private Publisher AddHolder(CatalogueParentKind kind, EpisodeUrlOwnerIds ids)
    {
        var indexing = new CatalogueIndexingSource
        {
            SpotifyId = ids.SpotifyShowId,
            AppleId = ids.ApplePodcastId,
            YouTubeChannelId = ids.YouTubeChannelId
        };
        if (kind == CatalogueParentKind.NewsOrganisation)
        {
            var organisation = new NewsOrganisation(_fixture.CreateTitle()) { Indexing = indexing };
            _organisations.Add(organisation);
            return organisation;
        }

        var show = new TvShow(_fixture.CreateTitle()) { Indexing = indexing };
        _shows.Add(show);
        return show;
    }

    /// <summary>A stored parent that holds no owner id, so only its id and name can collide.</summary>
    private Guid AddUnrelatedParent(CatalogueParentKind kind, string name)
    {
        switch (kind)
        {
            case CatalogueParentKind.NewsOrganisation:
                var organisation = new NewsOrganisation(name);
                _organisations.Add(organisation);
                return organisation.Id;
            case CatalogueParentKind.TvShow:
                var show = new TvShow(name);
                _shows.Add(show);
                return show.Id;
            default:
                var newsShow = new NewsShow(name) { NewsOrganisationId = _fixture.CreateGuid() };
                _newsShows.Add(newsShow);
                return newsShow.Id;
        }
    }

    private Publisher SavedParent(CatalogueParentKind kind) => kind == CatalogueParentKind.NewsOrganisation
        ? _organisations.Should().ContainSingle().Subject
        : _shows.Should().ContainSingle().Subject;

    private static CatalogueIndexingSource? IndexingOf(Publisher parent) => parent switch
    {
        NewsOrganisation organisation => organisation.Indexing,
        TvShow show => show.Indexing,
        _ => null
    };

    private static FileKeyKind FileKeyKindOf(CatalogueParentKind kind) =>
        kind == CatalogueParentKind.NewsOrganisation ? FileKeyKind.NewsOrganisation : FileKeyKind.TvShow;

    private static async IAsyncEnumerable<T> Yield<T>(IEnumerable<T> items)
    {
        foreach (var item in items.ToList())
        {
            yield return item;
            await Task.Yield();
        }
    }
}
