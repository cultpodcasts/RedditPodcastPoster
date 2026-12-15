using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Configuration.Options;
using RedditPodcastPoster.Episodes.TestSupport;
using RedditPodcastPoster.Episodes.TestSupport.Fakes;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.ContentKinds;
using RedditPodcastPoster.Models.StagedSubmissions;
using RedditPodcastPoster.Persistence.Abstractions.FileKeys;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.PodcastServices.Abstractions;
using RedditPodcastPoster.PodcastServices.Abstractions.Categorisers;
using RedditPodcastPoster.PodcastServices.Abstractions.Heroes;
using RedditPodcastPoster.PodcastServices.Abstractions.Models;
using RedditPodcastPoster.PodcastServices.Apple.Categorisers;
using RedditPodcastPoster.PodcastServices.Apple.Models;
using RedditPodcastPoster.PodcastServices.Spotify.Categorisers;
using RedditPodcastPoster.PodcastServices.Spotify.Models;
using RedditPodcastPoster.PodcastServices.YouTube.Models;
using RedditPodcastPoster.PodcastServices.YouTube.Services;
using RedditPodcastPoster.Subjects.Enrichers;
using RedditPodcastPoster.Subjects.Factories;
using RedditPodcastPoster.Subjects.Models;
using RedditPodcastPoster.Catalogue.Authority;
using RedditPodcastPoster.UrlSubmission.Categorisation;
using RedditPodcastPoster.UrlSubmission.Enrichers;
using RedditPodcastPoster.UrlSubmission.Factories;
using RedditPodcastPoster.UrlSubmission.Languages;
using RedditPodcastPoster.UrlSubmission.Matching;
using RedditPodcastPoster.UrlSubmission.Models;
using RedditPodcastPoster.UrlSubmission.Processors;
using RedditPodcastPoster.UrlSubmission.Services;
using RedditPodcastPoster.UrlSubmission.Staging;
using RedditPodcastPoster.UrlSubmission.Submitters;
using RedditPodcastPoster.People.Models;

namespace RedditPodcastPoster.UrlSubmission.Tests.BusinessRules.UrlSubmission;

/// <summary>
/// #1805: committing a staged item attaches each other stored URL through <see cref="StagedSubmissionCommitWriter.AttachUrl"/>.
/// Until now that was covered over the planner's result shapes only. Here the writer drives the real
/// <see cref="UrlSubmitter"/>, <see cref="UrlCategoriser"/>, <see cref="CategorisedItemProcessor"/>,
/// <see cref="PodcastProcessor"/>, <see cref="EpisodeEnricher"/>, <see cref="CatalogueLanguageGate"/>,
/// and the real <see cref="EpisodeHelper"/> matcher over in-memory repositories. The <see cref="ServiceLinkConflictGate"/> is wired but inert
/// here (the writer uses the default CreateNew choice); a Conflict comes from the writer's matched-id check (#1823 tracks the gate path).
/// The only fakes are the Spotify, Apple and YouTube lookups (the HTTP edge), which answer what the platform would for a URL,
/// plus the subject and guest enrichers and the hero promoter, which this path does not exercise.
/// </summary>
public class StagedSubmissionAttachUrlRealMatcherRules
{
    private const string PodcastName = "The Cult on the Cape";
    private const string AudioTitle = "Episode 44 Stories from the Stand";
    private const string YouTubeTitle = "The Cult on the Cape | Episode 44 - Stories from the Stand";

    private static readonly DateTime AudioRelease = DomainTestFixture.UtcAtTime(-100, new TimeSpan(10, 0, 0));
    private static readonly DateTime LateYouTubeRelease = AudioRelease.AddDays(82).AddHours(11);
    private static readonly TimeSpan AudioLength = new(0, 32, 37);

    private readonly AutoMocker _mocker = new();
    private readonly DomainTestFixture _fixture = new();
    private readonly InMemoryEpisodeRepository _episodes = new();
    private readonly InMemoryPodcastRepository _podcasts = new();
    private readonly FakeSpotifyEdge _spotify = new();
    private readonly FakeAppleEdge _apple = new();
    private readonly FakeYouTubeEdge _youTube = new();
    private readonly Podcast _podcast;
    private readonly Episode _committed;
    private readonly string _spotifyId;

    public StagedSubmissionAttachUrlRealMatcherRules()
    {
        _podcast = _fixture.CreatePodcast(p => p.Name = PodcastName);
        _podcasts.Seed(_podcast);
        _spotifyId = _fixture.CreateSpotifyId();
        // The item the staged commit just wrote from its Spotify URL: audio only, no Apple, no YouTube.
        _committed = _fixture.BuildEpisode()
            .WithPodcast(_podcast)
            .WithTitle(AudioTitle)
            .WithDescription("Stories from the witness stand about the Cult on the Cape trial.")
            .WithRelease(AudioRelease)
            .WithLength(AudioLength)
            .WithSpotify(_spotifyId, _fixture.DefaultSpotifyUrl(_spotifyId))
            .Customize(e => e.Subjects = ["Cult trial"])
            .Create();
        _episodes.Seed(_committed);
    }

    [Fact(DisplayName =
        "Committed Spotify episode, then the Apple URL of the same episode: the real matcher enriches that episode, " +
        "the outcome is Attached, the stored episode now holds its Apple link beside the Spotify one, and no second episode exists.")]
    public async Task apple_url_of_the_same_episode_attaches_to_the_committed_item()
    {
        // Arrange
        var appleId = _fixture.CreateAppleId();
        var appleUrl = _fixture.DefaultAppleUrl(appleId);
        _apple.Serve(appleUrl, AppleItem(appleId, appleUrl, AudioTitle, AudioRelease, AudioLength));

        // Act
        var result = await Attach(appleUrl);

        // Assert
        result.Outcome.Should().Be(StagedSubmissionUrlOutcome.Attached);
        var stored = await StoredEpisodes();
        stored.Should().ContainSingle("attaching a URL never creates a second item");
        var item = stored.Single();
        item.Id.Should().Be(_committed.Id);
        EpisodeServicePresence.AppleEpisodeId(item).Should().Be(appleId);
        EpisodeServicePresence.TryGetUrl(item, ServiceKeys.Apple).Should().Be(appleUrl);
        EpisodeServicePresence.SpotifyEpisodeId(item).Should().Be(_spotifyId);
    }

    [Fact(DisplayName =
        "The Apple URL of a DIFFERENT episode of the same podcast is NotMatched: the real matcher finds no stored episode " +
        "for it, the submit would have created a second item, so nothing is written and the committed episode is untouched.")]
    public async Task apple_url_of_a_different_episode_is_not_matched_and_creates_nothing()
    {
        // Arrange
        var otherAppleId = _fixture.CreateAppleId();
        var otherUrl = _fixture.DefaultAppleUrl(otherAppleId);
        _apple.Serve(otherUrl, AppleItem(
            otherAppleId, otherUrl, "Gardening Basics Revisited",
            AudioRelease.AddDays(14), AudioLength + TimeSpan.FromMinutes(11)));

        // Act
        var result = await Attach(otherUrl);

        // Assert
        result.Outcome.Should().Be(StagedSubmissionUrlOutcome.NotMatched);
        _episodes.SavedEpisodes.Should().BeEmpty("a NotMatched URL writes nothing");
        var stored = await StoredEpisodes();
        stored.Should().ContainSingle().Which.Id.Should().Be(_committed.Id);
        EpisodeServicePresence.AppleEpisodeId(stored.Single()).Should().BeNull();
    }

    [Fact(DisplayName =
        "An Apple URL already owned by ANOTHER stored episode is a Conflict: the real submit resolves it to that other " +
        "episode, never to the committed item, so neither episode is written.")]
    public async Task apple_url_owned_by_another_episode_is_a_conflict()
    {
        // Arrange
        var appleId = _fixture.CreateAppleId();
        var appleUrl = _fixture.DefaultAppleUrl(appleId);
        var owner = _fixture.BuildEpisode()
            .WithPodcast(_podcast)
            .WithTitle("Episode 31 The Harbour Meeting")
            .WithDescription("A meeting at the harbour.")
            .WithRelease(AudioRelease.AddDays(-60))
            .WithLength(TimeSpan.FromMinutes(41))
            .WithApple(appleId, appleUrl)
            .Customize(e => e.Subjects = ["Cult trial"])
            .Create();
        _episodes.Seed(owner);
        _apple.Serve(appleUrl, AppleItem(appleId, appleUrl, owner.Title, owner.ReleaseUtc, owner.Length));

        // Act
        var result = await Attach(appleUrl);

        // Assert
        result.Outcome.Should().Be(StagedSubmissionUrlOutcome.Conflict);
        _episodes.SavedEpisodes.Should().BeEmpty("a Conflict writes nothing");
        var stored = await StoredEpisodes();
        stored.Should().HaveCount(2);
        EpisodeServicePresence.AppleEpisodeId(stored.Single(e => e.Id == owner.Id)).Should().Be(appleId);
        EpisodeServicePresence.AppleEpisodeId(stored.Single(e => e.Id == _committed.Id)).Should().BeNull();
    }

    [Fact(DisplayName =
        "An Apple URL the committed item already holds is Attached with no write, so resuming an interrupted commit " +
        "reports the URL again without touching the episode.")]
    public async Task apple_url_already_on_the_committed_item_is_attached_without_a_write()
    {
        // Arrange
        var appleId = _fixture.CreateAppleId();
        var appleUrl = _fixture.DefaultAppleUrl(appleId);
        var held = await StoredEpisodes();
        var withApple = held.Single();
        EpisodeServicePresence.SetAppleIdentity(withApple, appleId);
        EpisodeServicePresence.Upsert(withApple, ServiceKeys.Apple, appleUrl, null);
        _episodes.Seed(withApple);
        _apple.Serve(appleUrl, AppleItem(appleId, appleUrl, AudioTitle, AudioRelease, AudioLength));

        // Act
        var result = await Attach(appleUrl);

        // Assert
        result.Outcome.Should().Be(StagedSubmissionUrlOutcome.Attached);
        _episodes.SavedEpisodes.Should().BeEmpty();
        (await StoredEpisodes()).Should().ContainSingle();
    }

    [Fact(DisplayName =
        "The YouTube URL of the same episode, uploaded months after the audio with the same Episode N, title stem and " +
        "duration band, is Attached by the real matcher (#1806 late-upload rule) and the stored episode gains its YouTube id.")]
    public async Task late_youtube_url_of_the_same_numbered_episode_attaches()
    {
        // Arrange
        var youTubeId = _fixture.CreateYouTubeId();
        var youTubeUrl = _fixture.DefaultYouTubeUrl(youTubeId);
        _youTube.Serve(youTubeUrl, YouTubeItem(
            youTubeId, youTubeUrl, YouTubeTitle, LateYouTubeRelease,
            AudioLength + TimeSpan.FromSeconds(1)));

        // Act
        var result = await Attach(youTubeUrl);

        // Assert
        result.Outcome.Should().Be(StagedSubmissionUrlOutcome.Attached);
        var stored = await StoredEpisodes();
        stored.Should().ContainSingle();
        EpisodeServicePresence.YouTubeEpisodeId(stored.Single()).Should().Be(youTubeId);
        stored.Single().Id.Should().Be(_committed.Id);
    }

    [Fact(DisplayName =
        "A late YouTube URL with a DIFFERENT Episode N is NotMatched: two numbered episodes are never the same episode, " +
        "so the real matcher refuses it and no second item is created.")]
    public async Task late_youtube_url_of_a_different_numbered_episode_is_not_matched()
    {
        // Arrange
        var youTubeId = _fixture.CreateYouTubeId();
        var youTubeUrl = _fixture.DefaultYouTubeUrl(youTubeId);
        _youTube.Serve(youTubeUrl, YouTubeItem(
            youTubeId, youTubeUrl, "The Cult on the Cape | Episode 45 - Stories from the Stand",
            LateYouTubeRelease, AudioLength + TimeSpan.FromSeconds(1)));

        // Act
        var result = await Attach(youTubeUrl);

        // Assert
        result.Outcome.Should().Be(StagedSubmissionUrlOutcome.NotMatched);
        _episodes.SavedEpisodes.Should().BeEmpty();
        var stored = await StoredEpisodes();
        stored.Should().ContainSingle();
        EpisodeServicePresence.YouTubeEpisodeId(stored.Single()).Should().BeNull();
    }

    private async Task<StagedSubmissionCommitUrl> Attach(Uri url)
    {
        var writer = CreateWriter();
        var request = new StagedCommitWriteRequest(
            _fixture.DefaultSpotifyUrl(_spotifyId),
            new IndexingContext(),
            new StagedSubmissionDecision
            {
                Kind = ContentKind.Episode,
                ParentKind = StagedSubmissionParentKind.Podcast,
                ParentId = _podcast.Id
            },
            _podcast.Id,
            NewParent: false,
            ChildId: _committed.Id,
            ChildTitle: null,
            ChildDescription: null,
            NewParentName: null);
        return await writer.AttachUrl(request, url);
    }

    private async Task<List<Episode>> StoredEpisodes() => await _episodes.GetByPodcastId(_podcast.Id).ToListAsync();

    /// <summary>The real submit chain over in-memory stores; only the platform lookups and unused enrichers are fakes.</summary>
    private StagedSubmissionCommitWriter CreateWriter()
    {
        var helper = new EpisodeHelper(NullLogger<EpisodeHelper>.Instance);
        var enricher = new EpisodeEnricher(
            new DescriptionHelper(),
            EpisodeDomainTestServices.CreateEnrichmentApplicator(),
            NullLogger<EpisodeEnricher>.Instance);
        var factory = new EpisodeFactory(
            new DescriptionHelper(), Options.Create(new PostingCriteria
            {
                MinimumDuration = TimeSpan.FromMinutes(1),
                TweetDays = 2,
                RedditDays = 2,
                BlueSkyDays = 2,
                CategoriserDays = 2
            }),
            NullLogger<EpisodeFactory>.Instance);

        var subjects = _mocker.GetMock<ISubjectEnricher>();
        subjects.Setup(x => x.EnrichSubjects(It.IsAny<Episode>(), It.IsAny<SubjectEnrichmentOptions?>()))
            .ReturnsAsync(new EnrichSubjectsResult(["Cult trial"], []));
        var subjectOptions = _mocker.GetMock<ISubjectEnrichmentOptionsFactory>();
        subjectOptions.Setup(x => x.CreateAsync(It.IsAny<Podcast>(), It.IsAny<Episode?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SubjectEnrichmentOptions(null, null, null, string.Empty));
        var guests = _mocker.GetMock<IEpisodeGuestEnricher>();
        guests.Setup(x => x.EnrichGuests(It.IsAny<Episode>(), It.IsAny<GuestEnrichmentOptions?>()))
            .ReturnsAsync(new EnrichGuestsResult([], []));

        var podcastProcessor = new PodcastProcessor(
            helper, enricher, factory, subjects.Object, subjectOptions.Object, guests.Object,
            NullLogger<PodcastProcessor>.Instance);
        var processor = new CategorisedItemProcessor(
            podcastProcessor,
            _podcasts,
            _episodes,
            Mock.Of<IPodcastAndEpisodeFactory>(),
            Mock.Of<IHeroEpisodePromoter>(),
            NullLogger<CategorisedItem>.Instance,
            new CatalogueLanguageGate(new CatalogueLanguageDetector(), Mock.Of<ISupportedLanguageRegistrar>()),
            catalogueKindSubmitter: null,
            serviceLinkConflictGate: new ServiceLinkConflictGate(helper, NullLogger<ServiceLinkConflictGate>.Instance));
        var categoriser = new UrlCategoriser(
            _spotify,
            _apple,
            _youTube,
            _episodes,
            Mock.Of<INonPodcastServiceCategoriser>(),
            Mock.Of<INonPodcastServiceAdapterResolver>(),
            NullLogger<UrlCategoriser>.Instance);
        var submitter = new UrlSubmitter(
            _podcasts,
            categoriser,
            processor,
            NullLogger<UrlSubmitter>.Instance,
            Mock.Of<ICatalogueParentLookup>(),
            Mock.Of<ICatalogueParentSubmitter>(),
            Mock.Of<IEpisodeUrlRouter>(),
            new CatalogueOwnershipGuard(Mock.Of<IUrlMembershipLookup>()));

        return new StagedSubmissionCommitWriter(
            submitter,
            Mock.Of<ICatalogueParentFromOwnerCreator>(),
            _podcasts,
            _episodes,
            Mock.Of<IFilmRepository>(),
            Mock.Of<ITvShowRepository>(),
            Mock.Of<ITvShowEpisodeRepository>(),
            Mock.Of<INewsOrganisationRepository>(),
            Mock.Of<INewsReportRepository>(),
            Mock.Of<IFileKeyAllocator>(),
            Mock.Of<ICatalogueIdentityEnricher>(),
            Mock.Of<ILookupRepository>());
    }

    private ResolvedAppleItem AppleItem(long id, Uri url, string title, DateTime release, TimeSpan length) =>
        new(1L, id, PodcastName, string.Empty, string.Empty, title, "A discussion of the Cult on the Cape trial.",
            release, length, url, false, null);

    private ResolvedYouTubeItem YouTubeItem(string id, Uri url, string title, DateTime release, TimeSpan length) =>
        new(_fixture.CreateYouTubeChannelId(), id, PodcastName, string.Empty, string.Empty, title,
            "A discussion of the Cult on the Cape trial.", release, length, url, false, null, null);

    /// <summary>What Spotify answers: the item for a served URL; a catalogue search by criteria finds nothing.</summary>
    private sealed class FakeSpotifyEdge : ISpotifyUrlCategoriser
    {
        public Task<ResolvedSpotifyItem> Resolve(Podcast? podcast, IEnumerable<Episode> episodes, Uri url,
            IndexingContext indexingContext) => throw new InvalidOperationException($"Spotify was not asked for '{url}'.");

        public Task<ResolvedSpotifyItem?> Resolve(PodcastServiceSearchCriteria criteria, Podcast? matchingPodcast,
            IndexingContext indexingContext) => Task.FromResult<ResolvedSpotifyItem?>(null);
    }

    /// <summary>What Apple answers: the item for a served URL; a catalogue search by criteria finds nothing.</summary>
    private sealed class FakeAppleEdge : IAppleUrlCategoriser
    {
        private readonly Dictionary<Uri, ResolvedAppleItem> _byUrl = [];

        public void Serve(Uri url, ResolvedAppleItem item) => _byUrl[url] = item;

        public Task<ResolvedAppleItem> Resolve(Podcast? podcasts, IEnumerable<Episode> episodes, Uri url,
            IndexingContext indexingContext) => Task.FromResult(_byUrl[url]);

        public Task<ResolvedAppleItem?> Resolve(PodcastServiceSearchCriteria criteria, Podcast? matchingPodcast,
            IndexingContext indexingContext) => Task.FromResult<ResolvedAppleItem?>(null);
    }

    /// <summary>What YouTube answers: the item for a served URL; a catalogue search by criteria finds nothing.</summary>
    private sealed class FakeYouTubeEdge : IYouTubeUrlCategoriser
    {
        private readonly Dictionary<Uri, ResolvedYouTubeItem> _byUrl = [];

        public void Serve(Uri url, ResolvedYouTubeItem item) => _byUrl[url] = item;

        public Task<ResolvedYouTubeItem?> Resolve(Podcast? podcasts, IList<Episode> podcastEpisodes, Uri url,
            IndexingContext indexingContext) => Task.FromResult<ResolvedYouTubeItem?>(_byUrl[url]);

        public Task<ResolvedYouTubeItem?> Resolve(PodcastServiceSearchCriteria criteria, Podcast? matchingPodcast,
            IList<Episode> episodes, IndexingContext indexingContext) => Task.FromResult<ResolvedYouTubeItem?>(null);
    }
}
