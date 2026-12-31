using System.Linq.Expressions;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Episodes.TestSupport;
using RedditPodcastPoster.Episodes.TestSupport.Fakes;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Models.Cosmos;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.Films;
using RedditPodcastPoster.Models.News;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.Models.Services;
using RedditPodcastPoster.Models.TvShows;
using RedditPodcastPoster.Persistence.Abstractions.FileKeys;
using RedditPodcastPoster.Persistence.FileKeys;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.PodcastServices.Abstractions.Categorisers;
using RedditPodcastPoster.PodcastServices.Abstractions.Heroes;
using RedditPodcastPoster.PodcastServices.Abstractions.Models;
using RedditPodcastPoster.PodcastServices.Handlers;
using RedditPodcastPoster.Tubi.Matching;
using RedditPodcastPoster.Catalogue.Authority;
using RedditPodcastPoster.UrlSubmission.Categorisation;
using RedditPodcastPoster.UrlSubmission.Languages;
using RedditPodcastPoster.UrlSubmission.Tests.Support;
using RedditPodcastPoster.UrlSubmission.Models;
using RedditPodcastPoster.UrlSubmission.Planning;
using RedditPodcastPoster.UrlSubmission.Processors;
using RedditPodcastPoster.UrlSubmission.Services;
using RedditPodcastPoster.People.Enrichers;
using RedditPodcastPoster.People.Models;
using RedditPodcastPoster.Subjects.Enrichers;
using RedditPodcastPoster.Subjects.Models;
using RedditPodcastPoster.Subjects.Factories;
using RedditPodcastPoster.Text.TitleCasing;
using RedditPodcastPoster.DependencyInjection;
using RedditPodcastPoster.Models.People;
using RedditPodcastPoster.UrlSubmission.Enrichers;
using Xunit;

namespace RedditPodcastPoster.UrlSubmission.Tests.BusinessRules.UrlSubmission;

public class CatalogueKindSubmitRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private readonly List<Film> _films = [];
    private readonly List<TvShow> _shows = [];
    private readonly List<TvShowEpisode> _episodes = [];
    private readonly List<NewsOrganisation> _organisations = [];
    private readonly List<NewsReport> _reports = [];

    public CatalogueKindSubmitRules()
    {
        _mocker.Use<TimeProvider>(TimeProvider.System);
        _mocker.Use(Options.Create(new SubmitContentTypesOptions()));
        _mocker.Use<INonPodcastServiceAdapterResolver>(NonPodcastSubmitAdapterResolverSupport.Create());
        _mocker.GetMock<ICatalogueIdentityEnricher>()
            .Setup(x => x.ResolveFilmAsync(
                It.IsAny<string>(),
                It.IsAny<int?>(),
                It.IsAny<CatalogueIdentityChoice>(),
                It.IsAny<string?>(),
                It.IsAny<CancellationToken>(), It.IsAny<TimeSpan?>()))
            .ReturnsAsync(CatalogueIdentityAdmission.Proceed());
        _mocker.GetMock<ICatalogueIdentityEnricher>()
            .Setup(x => x.ResolveTvShowEpisodeAsync(
                It.IsAny<TvShow>(),
                It.IsAny<string>(),
                It.IsAny<CatalogueIdentityChoice>(),
                It.IsAny<string?>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(CatalogueIdentityAdmission.Proceed());
        _mocker.GetMock<IFilmRepository>()
            .Setup(x => x.GetBy(It.IsAny<Expression<Func<Film, bool>>>()))
            .ReturnsAsync((Expression<Func<Film, bool>> predicate) =>
                FirstOrDefaultIgnoringMissingServiceKey(_films, predicate));
        _mocker.GetMock<IFilmRepository>()
            .Setup(x => x.GetAllBy(It.IsAny<Expression<Func<Film, bool>>>()))
            .Returns((Expression<Func<Film, bool>> predicate) => Yield(_films.Where(predicate.Compile())));
        _mocker.GetMock<IFilmRepository>()
            .Setup(x => x.Save(It.IsAny<Film>()))
            .Callback<Film>(_films.Add)
            .Returns(Task.CompletedTask);
        _mocker.GetMock<IFilmRepository>()
            .Setup(x => x.Update(It.IsAny<Guid>(), It.IsAny<Func<Film, bool>>()))
            .ReturnsAsync((Guid id, Func<Film, bool> mutate) =>
            {
                var film = _films.FirstOrDefault(item => item.Id == id);
                if (film is null)
                {
                    return null;
                }

                mutate(film);
                return film;
            });
        _mocker.GetMock<ITvShowRepository>()
            .Setup(x => x.GetAllBy(It.IsAny<Expression<Func<TvShow, bool>>>()))
            .Returns(Empty<TvShow>());
        _mocker.GetMock<ITvShowRepository>()
            .Setup(x => x.Save(It.IsAny<TvShow>()))
            .Callback<TvShow>(_shows.Add)
            .Returns(Task.CompletedTask);
        _mocker.GetMock<ITvShowEpisodeRepository>()
            .Setup(x => x.GetBy(It.IsAny<Expression<Func<TvShowEpisode, bool>>>()))
            .ReturnsAsync((Expression<Func<TvShowEpisode, bool>> predicate) =>
                FirstOrDefaultIgnoringMissingServiceKey(_episodes, predicate));
        _mocker.GetMock<ITvShowEpisodeRepository>()
            .Setup(x => x.Save(It.IsAny<TvShowEpisode>()))
            .Callback<TvShowEpisode>(_episodes.Add)
            .Returns(Task.CompletedTask);
        _mocker.GetMock<ITvShowEpisodeRepository>()
            .Setup(x => x.GetTvShowEpisodeWithETag(It.IsAny<Guid>(), It.IsAny<Guid>()))
            .ReturnsAsync((Guid showId, Guid episodeId) =>
            {
                var episode = _episodes.FirstOrDefault(item =>
                    item.TvShowId == showId && item.Id == episodeId);
                return episode is null ? null : new ETagged<TvShowEpisode>(episode, "etag-1");
            });
        _mocker.GetMock<ITvShowEpisodeRepository>()
            .Setup(x => x.TryReplace(It.IsAny<TvShowEpisode>(), It.IsAny<string>()))
            .ReturnsAsync(true);
        _mocker.GetMock<INewsOrganisationRepository>()
            .Setup(x => x.GetAllBy(It.IsAny<Expression<Func<NewsOrganisation, bool>>>()))
            .Returns(Empty<NewsOrganisation>());
        _mocker.GetMock<INewsOrganisationRepository>()
            .Setup(x => x.Save(It.IsAny<NewsOrganisation>()))
            .Callback<NewsOrganisation>(_organisations.Add)
            .Returns(Task.CompletedTask);
        _mocker.GetMock<INewsReportRepository>()
            .Setup(x => x.GetBy(It.IsAny<Expression<Func<NewsReport, bool>>>()))
            .ReturnsAsync((Expression<Func<NewsReport, bool>> predicate) =>
                FirstOrDefaultIgnoringMissingServiceKey(_reports, predicate));
        _mocker.GetMock<INewsReportRepository>()
            .Setup(x => x.Save(It.IsAny<NewsReport>()))
            .Callback<NewsReport>(_reports.Add)
            .Returns(Task.CompletedTask);
        _mocker.GetMock<INewsReportRepository>()
            .Setup(x => x.GetNewsReportWithETag(It.IsAny<Guid>(), It.IsAny<Guid>()))
            .ReturnsAsync((Guid organisationId, Guid reportId) =>
            {
                var report = _reports.FirstOrDefault(item =>
                    item.NewsOrganisationId == organisationId && item.Id == reportId);
                return report is null ? null : new ETagged<NewsReport>(report, "etag-1");
            });
        _mocker.GetMock<INewsReportRepository>()
            .Setup(x => x.TryReplace(It.IsAny<NewsReport>(), It.IsAny<string>()))
            .ReturnsAsync(true);
        TakenFileKeys<IFilmRepository, Film>(_films);
        StoredServiceUrls<IFilmRepository, Film>(_films);
        StoredServiceUrls<ITvShowEpisodeRepository, TvShowEpisode>(_episodes);
        StoredServiceUrls<INewsReportRepository, NewsReport>(_reports);
        TakenFileKeys<ITvShowRepository, TvShow>(_shows);
        TakenFileKeys<INewsOrganisationRepository, NewsOrganisation>(_organisations);
        _mocker.Use<IFileKeyClaimStore>(new InMemoryFileKeyClaimStore());
        _mocker.Use<IFileKeyAllocator>(_mocker.CreateInstance<FileKeyAllocator>());
        // Synthetic subject matcher honouring the options the real SubjectEnricher reads: a term named in the
        // description is applied unless the options ignore it; with no hit, the options' default subject applies.
        _mocker.GetMock<ISubjectEnricher>()
            .Setup(x => x.EnrichSubjects(It.IsAny<Episode>(), It.IsAny<SubjectEnrichmentOptions?>()))
            .ReturnsAsync((Episode episode, SubjectEnrichmentOptions? options) =>
            {
                _subjectOptions.Add(options);
                var hits = new[] { SyntheticSubject, ParentIgnoredSubject, LanguageIgnoredSubject }
                    .Where(term => episode.Description.Contains(term, StringComparison.Ordinal) ||
                                   episode.Title.Contains(term, StringComparison.Ordinal))
                    .Where(term => options?.IgnoredSubjects?.Contains(term, StringComparer.OrdinalIgnoreCase) != true)
                    .ToList();
                if (hits.Count == 0 && !string.IsNullOrWhiteSpace(options?.DefaultSubject))
                {
                    hits.Add(options.DefaultSubject);
                }

                episode.Subjects.AddRange(hits);
                return new EnrichSubjectsResult([.. hits], []);
            });
        // Synthetic guest matcher honouring TitleOnly: description hits only when TitleOnly is false
        // (catalogue submit); title hits always. Naming the "maybe" guest yields a low-confidence suggestion.
        _mocker.GetMock<IEpisodeGuestEnricher>()
            .Setup(x => x.EnrichGuests(It.IsAny<Episode>(), It.IsAny<GuestEnrichmentOptions?>()))
            .ReturnsAsync((Episode episode, GuestEnrichmentOptions? options) =>
            {
                _guestOptions.Add(options);
                var titleOnly = options?.TitleOnly ?? true;
                bool Mentions(string name) =>
                    episode.Title.Contains(name, StringComparison.Ordinal) ||
                    (!titleOnly && episode.Description.Contains(name, StringComparison.Ordinal));
                var additions = Mentions(SyntheticGuest)
                    ? new[] { new PersonMatch(new Person(SyntheticGuest), [new PersonMatchResult(SyntheticGuest, 1)]) }
                    : [];
                var suggestions = Mentions(SuggestedGuest)
                    ? new[] { new PersonMatch(new Person(SuggestedGuest), [new PersonMatchResult(SuggestedGuest, 1)]) }
                    : [];
                if (additions.Length > 0)
                {
                    episode.Guests = [SyntheticGuest];
                }

                return new EnrichGuestsResult(additions, suggestions);
            });
        // Real options factory; only the per-language ignore list is synthetic.
        _mocker.GetMock<ITitleCasingRulesProvider>()
            .Setup(x => x.GetIgnoredSubjectsAsync(It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string? language, CancellationToken _) =>
                language == IgnoringLanguage ? [LanguageIgnoredSubject] : []);
        _mocker.GetMock<IAsyncInstance<ITitleCasingRulesProvider>>()
            .Setup(x => x.GetAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(_mocker.GetMock<ITitleCasingRulesProvider>().Object);
        _mocker.Use<ISubjectEnrichmentOptionsFactory>(_mocker.CreateInstance<SubjectEnrichmentOptionsFactory>());
        // Every Discovery+ / HBO Max sibling page exists unless a test says otherwise.
        _mocker.GetMock<IWbdSiblingLinkResolver>()
            .Setup(x => x.Find(It.IsAny<StreamingService>(), It.IsAny<Uri>()))
            .ReturnsAsync((StreamingService service, Uri url) =>
                WbdCatalogueSiblingUrls.TryGet(service, url, out var sibling, out var siblingUrl)
                    ? new WbdSiblingLink(StreamingServiceWire.ToKey(sibling), siblingUrl)
                    : null);
        _mocker.Use<ICatalogueSubmitEnrichment>(_mocker.CreateInstance<CatalogueSubmitEnrichment>());
    }

    private readonly List<SubjectEnrichmentOptions?> _subjectOptions = [];
    private readonly List<GuestEnrichmentOptions?> _guestOptions = [];
    private const string SyntheticSubject = "Synthetic Subject Zeta";
    private const string ParentIgnoredSubject = "Synthetic Ignored Subject";
    private const string LanguageIgnoredSubject = "Synthetic Language Ignored";
    private const string IgnoringLanguage = "fr";
    private const string SyntheticGuest = "Synthetic Guest Ada";
    private const string SuggestedGuest = "Synthetic Maybe Guest";

    public static TheoryData<string> Kinds => ["film", "tv", "news"];

    private async Task<(SubmitResult Result, Publisher? Parent, object Saved)> SubmitKind(
        string kind,
        ResolvedNonPodcastServiceItem source,
        CategorisedItem? categorised = null)
    {
        UseEnabledFlag();
        var sut = _mocker.CreateInstance<CatalogueKindSubmitter>();
        var item = categorised ?? Categorised(source);
        switch (kind)
        {
            case "film":
                var film = await sut.TrySubmit(item, FilmOptions(source.Url!));
                return (film!, null, _films.Single());
            case "tv":
                var tv = await sut.TrySubmit(item, TvOptions(source.Url!));
                return (tv!, _shows.LastOrDefault(), _episodes.Single());
            default:
                var news = await sut.TrySubmit(item, NewsOptions(source.Url!));
                return (news!, _organisations.LastOrDefault(), _reports.Single());
        }
    }

    private static (List<string> Subjects, string[]? Guests, string Description) Enriched(object saved) => saved switch
    {
        Film film => (film.Subjects, film.Guests, film.Description),
        Playable playable => (playable.Subjects, playable.Guests, playable.Description),
        _ => throw new InvalidOperationException()
    };

    private ResolvedNonPodcastServiceItem KindSource(string description) =>
        Source(showName: _fixture.CreateTitle()) with { Description = description };

    [Theory(DisplayName =
        "When a film, TV episode or news report is created by a submit, it is stamped once with a UTC Created taken at creation, " +
        "because an Apple-URL post of a catalogue playable is allowed only for an item that has Created (#1929).")]
    [MemberData(nameof(Kinds))]
    public async Task created_is_stamped_on_every_catalogue_kind_create(string kind)
    {
        // Arrange
        var before = DateTime.UtcNow;
        var source = KindSource("A description");

        // Act
        var (_, _, saved) = await SubmitKind(kind, source);

        // Assert
        var created = saved switch
        {
            Film film => film.Created,
            Playable playable => playable.Created,
            _ => throw new InvalidOperationException()
        };
        created.Should().NotBeNull();
        created!.Value.Kind.Should().Be(DateTimeKind.Utc);
        created.Value.Should().BeOnOrAfter(before).And.BeOnOrBefore(DateTime.UtcNow);
    }

    [Theory(DisplayName =
        "When a film, TV episode or news report is submitted and its description names a subject and a guest, " +
        "then both are saved on the item, because these kinds get the podcast-episode enrichment before save.")]
    [MemberData(nameof(Kinds))]
    public async Task description_subject_and_guest_are_enriched(string kind)
    {
        // Arrange
        var source = KindSource($"About {SyntheticSubject}, with {SyntheticGuest}.");

        // Act
        var (_, _, saved) = await SubmitKind(kind, source);

        // Assert
        var enriched = Enriched(saved);
        enriched.Subjects.Should().Equal(SyntheticSubject);
        enriched.Guests.Should().Equal(SyntheticGuest);
        _guestOptions.Should().ContainSingle()
            .Which!.TitleOnly.Should().BeFalse(
                "catalogue submit must match guests in the description, not title only");
    }

    [Theory(DisplayName =
        "When a film, TV episode or news report is submitted with a guest named only in the description " +
        "(not the title), then that guest is still saved, because catalogue submit disables TitleOnly.")]
    [MemberData(nameof(Kinds))]
    public async Task description_only_guest_is_enriched_when_absent_from_title(string kind)
    {
        // Arrange — title has no guest name; description does (share-target TV / news / film pattern).
        var source = KindSource($"With {SyntheticGuest}.") with
        {
            Title = "Weekly briefing without the guest name"
        };

        // Act
        var (_, _, saved) = await SubmitKind(kind, source);

        // Assert
        Enriched(saved).Guests.Should().Equal(SyntheticGuest);
        _guestOptions.Should().ContainSingle().Which!.TitleOnly.Should().BeFalse();
    }

    [Theory(DisplayName =
        "When a submitted film, TV episode or news report has a blank description, then the fallback description " +
        "from another resolved service is saved and used for subject matching, as for a podcast episode.")]
    [MemberData(nameof(Kinds))]
    public async Task blank_description_uses_fallback_before_matching(string kind)
    {
        // Arrange
        var source = KindSource(string.Empty);
        var categorised = Categorised(source);
        var fallback = $"Fallback text about {SyntheticSubject}.";
        _mocker.GetMock<IDescriptionHelper>()
            .Setup(x => x.EnrichMissingDescription(categorised))
            .Returns(fallback);

        // Act
        var (_, _, saved) = await SubmitKind(kind, source, categorised);

        // Assert
        var enriched = Enriched(saved);
        enriched.Description.Should().Be(fallback);
        enriched.Subjects.Should().Equal(SyntheticSubject);
    }

    [Theory(DisplayName =
        "When a film, TV episode or news report submit tags subjects and guests, then the submit response carries " +
        "the subject additions, guest additions and low-confidence guest suggestions, as the podcast path does.")]
    [MemberData(nameof(Kinds))]
    public async Task submit_response_carries_enrichment_details(string kind)
    {
        // Arrange
        var source = KindSource($"{SyntheticSubject}; {SyntheticGuest}; {SuggestedGuest}.");

        // Act
        var (result, _, _) = await SubmitKind(kind, source);

        // Assert
        var details = result.SubmitEpisodeDetails;
        details.Should().NotBeNull();
        details!.Subjects.Should().Equal(SyntheticSubject);
        details.People!.Select(x => x.Person.Name).Should().Equal(SyntheticGuest);
        details.GuestSuggestions!.Select(x => x.Person.Name).Should().Equal(SuggestedGuest);
    }

    [Theory(DisplayName =
        "When a film, TV episode or news report is submitted from a streaming service, then the submit response's " +
        "service details name that service, because the item's links are copied onto the enrichment projection.")]
    [MemberData(nameof(Kinds))]
    public async Task submit_response_names_the_items_service(string kind)
    {
        // Arrange
        var source = KindSource("Plain.") with
        {
            StreamingService = StreamingService.CbcGem,
            Url = new Uri($"https://gem.cbc.ca/synthetic-{_fixture.CreateGuid():N}")
        };

        // Act
        var (result, _, saved) = await SubmitKind(kind, source);

        // Assert
        var details = result.SubmitEpisodeDetails!;
        details.ExtraServiceKeys.Should().Equal(StreamingServiceWire.ToKey(StreamingService.CbcGem));
        details.Spotify.Should().BeFalse();
        details.Apple.Should().BeFalse();
        details.YouTube.Should().BeFalse();
        var services = saved switch
        {
            Film film => film.Services,
            Playable playable => playable.Services,
            _ => null
        };
        services.Should().ContainSingle();
    }

    public static TheoryData<string> NewParentKinds => ["tv", "news"];

    [Theory(DisplayName =
        "When enrichment throws on a TV episode or news report submit that would create a new parent, then neither " +
        "the parent nor the item is saved, because the child is enriched before anything is persisted.")]
    [MemberData(nameof(NewParentKinds))]
    public async Task enrichment_failure_saves_nothing(string kind)
    {
        // Arrange
        _mocker.GetMock<ISubjectEnricher>()
            .Setup(x => x.EnrichSubjects(It.IsAny<Episode>(), It.IsAny<SubjectEnrichmentOptions?>()))
            .ThrowsAsync(new InvalidOperationException("synthetic subject store failure"));

        // Act
        var act = () => SubmitKind(kind, KindSource($"About {SyntheticSubject}."));

        // Assert
        await act.Should().ThrowAsync<InvalidOperationException>();
        _shows.Should().BeEmpty();
        _organisations.Should().BeEmpty();
        _episodes.Should().BeEmpty();
        _reports.Should().BeEmpty();
    }

    [Theory(DisplayName =
        "When a film, TV episode or news report description names no subject or guest, then none is saved, " +
        "because guest and subject enrichment read the item's own text.")]
    [MemberData(nameof(Kinds))]
    public async Task no_terms_means_no_subjects_or_guests(string kind)
    {
        // Act
        var (result, _, saved) = await SubmitKind(kind, KindSource("Nothing relevant here."));

        // Assert
        var enriched = Enriched(saved);
        enriched.Subjects.Should().BeEmpty();
        enriched.Guests.Should().BeNullOrEmpty();
        result.SubmitEpisodeDetails!.People.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "When a TV episode is submitted under an existing show with a default subject and no subject term matches, " +
        "then it gets the show's default subject, because subject options come from the parent.")]
    public async Task tv_episode_under_existing_show_gets_default_subject()
    {
        // Arrange
        var series = _fixture.CreateTitle();
        var show = new TvShow(series) { DefaultSubject = SyntheticSubject };
        _mocker.GetMock<ITvShowRepository>()
            .Setup(x => x.GetAllBy(It.IsAny<Expression<Func<TvShow, bool>>>()))
            .Returns(Yield([show]));

        // Act
        var (_, _, saved) = await SubmitKind("tv", Source(showName: series) with { Description = "Plain." });

        // Assert
        Enriched(saved).Subjects.Should().Equal(SyntheticSubject);
        _subjectOptions.Should().ContainSingle().Which!.DefaultSubject.Should().Be(SyntheticSubject);
    }

    [Fact(DisplayName =
        "When a news report is submitted under an existing organisation that ignores a subject, then that subject " +
        "is not applied even though the description names it, because the parent's ignore list is honoured.")]
    public async Task news_report_honours_parent_ignored_subjects()
    {
        // Arrange
        var name = _fixture.CreateTitle();
        var organisation = new NewsOrganisation(name) { IgnoredSubjects = [ParentIgnoredSubject] };
        _mocker.GetMock<INewsOrganisationRepository>()
            .Setup(x => x.GetAllBy(It.IsAny<Expression<Func<NewsOrganisation, bool>>>()))
            .Returns(Yield([organisation]));

        // Act
        var (_, _, saved) = await SubmitKind(
            "news", Source(showName: name) with { Description = $"{ParentIgnoredSubject} and {SyntheticSubject}." });

        // Assert
        Enriched(saved).Subjects.Should().Equal(SyntheticSubject);
    }

    [Fact(DisplayName =
        "When a TV episode's language has a per-language subject ignore list, then a subject on that list is not " +
        "applied, because subject options merge the language ignore list as for a podcast episode.")]
    public async Task tv_episode_honours_language_ignored_subjects()
    {
        // Arrange
        var series = _fixture.CreateTitle();
        var show = new TvShow(series) { Language = IgnoringLanguage };
        _mocker.GetMock<ITvShowRepository>()
            .Setup(x => x.GetAllBy(It.IsAny<Expression<Func<TvShow, bool>>>()))
            .Returns(Yield([show]));

        // Act
        var (_, _, saved) = await SubmitKind(
            "tv", Source(showName: series) with { Description = $"{LanguageIgnoredSubject} and {SyntheticSubject}." });

        // Assert
        Enriched(saved).Subjects.Should().Equal(SyntheticSubject);
        _subjectOptions.Single()!.IgnoredSubjects.Should().Contain(LanguageIgnoredSubject);
    }

    [Fact(DisplayName =
        "A news submit whose outlet name is Korean-only creates the news organisation with a key built from its id (news-id_…), never news- or news-_.")]
    public async Task non_latin_news_organisation_gets_id_key()
    {
        // Arrange
        UseEnabledFlag();
        var source = Source(showName: "오늘의 뉴스");
        var sut = _mocker.CreateInstance<CatalogueKindSubmitter>();

        // Act
        var result = await sut.TrySubmit(Categorised(source), NewsOptions(source.Url!));

        // Assert
        result!.EpisodeResult.Should().Be(SubmitResultState.Created);
        var organisation = _organisations.Should().ContainSingle().Subject;
        organisation.FileKey.Should().Be(
            FileKeyFactory.NewsOrganisationPrefix + FileKeyFactory.GetIdSlug(organisation.Id));
    }

    [Fact(DisplayName =
        "A series submit whose show name is Korean-only creates the TV show with a key built from its id (tvshow-id_…).")]
    public async Task non_latin_tv_show_gets_id_key()
    {
        // Arrange
        UseEnabledFlag();
        var sut = _mocker.CreateInstance<CatalogueKindSubmitter>();

        // Act
        var result = await sut.TrySubmit(Categorised(Source(showName: "주간 이야기")), TvOptions());

        // Assert
        result!.EpisodeResult.Should().Be(SubmitResultState.Created);
        var show = _shows.Should().ContainSingle().Subject;
        show.FileKey.Should().Be(FileKeyFactory.TvShowPrefix + FileKeyFactory.GetIdSlug(show.Id));
    }

    [Fact(DisplayName =
        "A film submit whose title is emoji-only creates the film with a key built from its id (film-id_…).")]
    public async Task emoji_only_film_gets_id_key()
    {
        // Arrange
        UseEnabledFlag();
        var source = Source() with { Title = "🎙️📻 ✨" };
        var sut = _mocker.CreateInstance<CatalogueKindSubmitter>();

        // Act
        var result = await sut.TrySubmit(Categorised(source), FilmOptions());

        // Assert
        result!.EpisodeResult.Should().Be(SubmitResultState.Created);
        var film = _films.Should().ContainSingle().Subject;
        film.FileKey.Should().Be(FileKeyFactory.FilmPrefix + FileKeyFactory.GetIdSlug(film.Id));
    }

    private void StoredServiceUrls<TRepository, TEntity>(List<TEntity> store)
        where TRepository : class, IFilterableRepository<TEntity> =>
        _mocker.GetMock<TRepository>()
            .Setup(x => x.GetAllBy(
                It.IsAny<Expression<Func<TEntity, bool>>>(),
                It.IsAny<Expression<Func<TEntity, Uri?>>>()))
            .Returns((Expression<Func<TEntity, bool>> selector, Expression<Func<TEntity, Uri?>> projection) =>
            {
                var project = projection.Compile();
                return Yield(WhereIgnoringMissingServiceKey(store, selector).Select(project));
            });

    /// <summary>
    /// Cosmos treats a missing <c>services[key]</c> as non-matching; in-memory Dictionary indexers throw.
    /// </summary>
    private static TEntity? FirstOrDefaultIgnoringMissingServiceKey<TEntity>(
        IEnumerable<TEntity> store,
        Expression<Func<TEntity, bool>> predicate) =>
        WhereIgnoringMissingServiceKey(store, predicate).FirstOrDefault();

    private static IEnumerable<TEntity> WhereIgnoringMissingServiceKey<TEntity>(
        IEnumerable<TEntity> store,
        Expression<Func<TEntity, bool>> predicate)
    {
        var compiled = predicate.Compile();
        foreach (var item in store)
        {
            bool matches;
            try
            {
                matches = compiled(item);
            }
            catch (KeyNotFoundException)
            {
                matches = false;
            }

            if (matches)
            {
                yield return item;
            }
        }
    }

    private void TakenFileKeys<TRepository, TEntity>(List<TEntity> store)
        where TRepository : class, IFilterableRepository<TEntity> =>
        _mocker.GetMock<TRepository>()
            .Setup(x => x.GetAllBy(
                It.IsAny<Expression<Func<TEntity, bool>>>(),
                It.IsAny<Expression<Func<TEntity, string>>>()))
            .Returns((Expression<Func<TEntity, bool>> selector, Expression<Func<TEntity, string>> projection) =>
                Yield(store.Where(selector.Compile()).Select(projection.Compile())));

    [Fact(DisplayName =
        "When the submit content-type flag is off, a made-as-film signal does not write a Film " +
        "and stays on the podcast episode path.")]
    public async Task flag_off_does_not_write_a_film()
    {
        // Arrange
        var sut = _mocker.CreateInstance<CatalogueKindSubmitter>();

        // Act
        var result = await sut.TrySubmit(Categorised(), FilmOptions());

        // Assert
        result.Should().BeNull();
        _films.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "When the submit content-type flag is on and the item is a standalone film, " +
        "submit writes a Film with no parent and does not return to the podcast path.")]
    public async Task flag_on_writes_a_film_without_a_parent()
    {
        // Arrange
        UseEnabledFlag();
        var poster = new Uri($"https://example.com/{_fixture.CreateYouTubeId()}");
        var source = Source() with { Image = poster };
        var sut = _mocker.CreateInstance<CatalogueKindSubmitter>();

        // Act
        var result = await sut.TrySubmit(Categorised(source), FilmOptions(source.Url!));

        // Assert
        result.Should().NotBeNull();
        result!.Episode.Should().BeNull();
        result.Podcast.Should().BeNull();
        result.EpisodeResult.Should().Be(SubmitResultState.Created);
        result.ContentKind.Should().Be(SubmitClassification.Film);
        result.PlayableId.Should().Be(_films[0].Id);
        _films.Should().ContainSingle();
        result.FilmSearchSource.Should().BeSameAs(_films[0], "the host indexes the saved film immediately");
        _films[0].Name.Should().Be(source.Title);
        _films[0].Services.Should().ContainKey("netflix");
        _films[0].Services!["netflix"].Url.Should().Be(source.Url);
        _films[0].Services!["netflix"].Image.Should().Be(poster);
        _episodes.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "When the submit content-type flag is on and no TvShow has that series name, " +
        "submit creates the TvShow and a TvShowEpisode and does not write a podcast episode.")]
    public async Task flag_on_creates_a_tv_show_and_episode()
    {
        // Arrange
        UseEnabledFlag();
        var series = _fixture.CreateTitle();
        var source = Source(showName: series);
        var sut = _mocker.CreateInstance<CatalogueKindSubmitter>();

        // Act
        var result = await sut.TrySubmit(Categorised(source), TvOptions(source.Url!));

        // Assert
        result!.EpisodeResult.Should().Be(SubmitResultState.Created);
        _shows.Should().ContainSingle();
        _shows[0].Name.Should().Be(series);
        _episodes.Should().ContainSingle();
        _episodes[0].TvShowId.Should().Be(_shows[0].Id);
        _episodes[0].TvShowName.Should().Be(series);
        _episodes[0].Title.Should().Be(source.Title);
        _films.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "When more than one TvShow already has the series name, submit refuses to attach " +
        "and does not write a TvShow episode, because the curator must choose the parent.")]
    public async Task duplicate_series_name_is_refused()
    {
        // Arrange
        UseEnabledFlag();
        var series = _fixture.CreateTitle();
        var existing = new[] { new TvShow(series), new TvShow(series) };
        _mocker.GetMock<ITvShowRepository>()
            .Setup(x => x.GetAllBy(It.IsAny<Expression<Func<TvShow, bool>>>()))
            .Returns(Yield(existing));
        var sut = _mocker.CreateInstance<CatalogueKindSubmitter>();

        // Act
        var act = () => sut.TrySubmit(Categorised(Source(showName: series)), TvOptions());

        // Assert
        await act.Should().ThrowAsync<AmbiguousParentNameException>();
        _episodes.Should().BeEmpty();
        _shows.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "When the submit content-type flag is on and the signal is news, " +
        "submit creates a NewsOrganisation and a NewsReport and does not write a Film.")]
    public async Task flag_on_creates_a_news_organisation_and_report()
    {
        // Arrange
        UseEnabledFlag();
        var organisation = _fixture.CreateTitle();
        var source = Source(showName: organisation);
        var sut = _mocker.CreateInstance<CatalogueKindSubmitter>();

        // Act
        var result = await sut.TrySubmit(Categorised(source), NewsOptions(source.Url!));

        // Assert
        result!.EpisodeResult.Should().Be(SubmitResultState.Created);
        _organisations.Should().ContainSingle();
        _organisations[0].Name.Should().Be(organisation);
        _reports.Should().ContainSingle();
        _reports[0].NewsOrganisationId.Should().Be(_organisations[0].Id);
        _reports[0].NewsOrganisationName.Should().Be(organisation);
        _films.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "When a news URL submit creates a NewsOrganisation, it is saved with bypass-short-episodes and " +
        "always-promote-as-hero on and no service ids, because those are the saved news defaults and a curator may " +
        "switch them off later.")]
    public async Task news_create_saves_the_news_default_flags()
    {
        // Arrange
        UseEnabledFlag();
        var source = Source(showName: _fixture.CreateTitle());
        var sut = _mocker.CreateInstance<CatalogueKindSubmitter>();

        // Act
        await sut.TrySubmit(Categorised(source), NewsOptions(source.Url!));

        // Assert
        var indexing = _organisations.Should().ContainSingle().Subject.Indexing!;
        indexing.BypassShortEpisodeChecking.Should().BeTrue();
        indexing.AlwaysPromoteAsHero.Should().BeTrue();
        indexing.IsAutoIndexed.Should().BeFalse();
        indexing.YouTubeChannelId.Should().BeNull();
    }

    [Fact(DisplayName =
        "When a news URL is submitted to an existing NewsOrganisation whose curator switched both flags off, the " +
        "report is added and the organisation is not saved or changed, because the news defaults apply only at " +
        "creation.")]
    public async Task report_into_existing_news_organisation_keeps_its_flags()
    {
        // Arrange
        UseEnabledFlag();
        var outlet = _fixture.CreateTitle();
        var existing = new NewsOrganisation(outlet)
        {
            Id = _fixture.CreateGuid(),
            Indexing = new CatalogueIndexingSource { BypassShortEpisodeChecking = false, AlwaysPromoteAsHero = false }
        };
        _mocker.GetMock<INewsOrganisationRepository>()
            .Setup(x => x.GetAllBy(It.IsAny<Expression<Func<NewsOrganisation, bool>>>()))
            .Returns((Expression<Func<NewsOrganisation, bool>> predicate) =>
                Yield(new[] { existing }.Where(predicate.Compile())));
        var source = OutletSource(TubiMovieUrl(), outlet);
        var sut = _mocker.CreateInstance<CatalogueKindSubmitter>();

        // Act
        var result = await sut.TrySubmit(Categorised(source), NewsOptions(source.Url!));

        // Assert
        result!.EpisodeResult.Should().Be(SubmitResultState.Created);
        _reports.Should().ContainSingle().Which.NewsOrganisationId.Should().Be(existing.Id);
        _organisations.Should().BeEmpty();
        existing.Indexing.BypassShortEpisodeChecking.Should().BeFalse();
        existing.Indexing.AlwaysPromoteAsHero.Should().BeFalse();
    }

    [Theory(DisplayName =
        "When a news URL submit creates a NewsOrganisation, the new report is appended to the hero list only when it " +
        "was released inside the week window, because the new organisation is saved with always-promote-as-hero on and " +
        "the classifier path must promote like the podcast submit does.")]
    [InlineData(1, true)]
    [InlineData(20, false)]
    public async Task news_create_promotes_hero_when_eligible(int daysAgo, bool expectPromoted)
    {
        // Arrange
        UseEnabledFlag();
        var source = Source(showName: _fixture.CreateTitle()) with { Release = DomainTestFixture.UtcDaysAgo(daysAgo) };
        var sut = _mocker.CreateInstance<CatalogueKindSubmitter>();

        // Act
        await sut.TrySubmit(Categorised(source), NewsOptions(source.Url!));

        // Assert
        _organisations.Should().ContainSingle();
        var report = _reports.Should().ContainSingle().Subject;
        VerifyHeroPromoted(report.Id, expectPromoted);
    }

    [Theory(DisplayName =
        "When a news URL is submitted to an existing NewsOrganisation, the new report from this week is appended to the " +
        "hero list only when the organisation is flagged always-promote-as-hero, because the flag must behave as it does " +
        "for a podcast submit.")]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(null, false)]
    public async Task report_into_existing_news_organisation_promotes_hero_only_when_flagged(
        bool? alwaysPromote, bool expectPromoted)
    {
        // Arrange
        UseEnabledFlag();
        var outlet = _fixture.CreateTitle();
        var existing = new NewsOrganisation(outlet)
        {
            Id = _fixture.CreateGuid(),
            Indexing = new CatalogueIndexingSource { AlwaysPromoteAsHero = alwaysPromote }
        };
        _mocker.GetMock<INewsOrganisationRepository>()
            .Setup(x => x.GetAllBy(It.IsAny<Expression<Func<NewsOrganisation, bool>>>()))
            .Returns((Expression<Func<NewsOrganisation, bool>> predicate) =>
                Yield(new[] { existing }.Where(predicate.Compile())));
        var source = OutletSource(TubiMovieUrl(), outlet) with { Release = DomainTestFixture.UtcDaysAgo(1) };
        var sut = _mocker.CreateInstance<CatalogueKindSubmitter>();

        // Act
        await sut.TrySubmit(Categorised(source), NewsOptions(source.Url!));

        // Assert
        var report = _reports.Should().ContainSingle().Subject;
        VerifyHeroPromoted(report.Id, expectPromoted);
    }

    [Theory(DisplayName =
        "When a TV URL is submitted to an existing TvShow, the new episode from this week is appended to the hero list " +
        "only when the show is flagged always-promote-as-hero, and a newly created show (no flag) is not promoted, " +
        "because TV shows have no hero default.")]
    [InlineData(true, false, true)]
    [InlineData(false, false, false)]
    [InlineData(null, true, false)]
    public async Task tv_submit_promotes_hero_only_when_show_flagged(
        bool? alwaysPromote, bool createShow, bool expectPromoted)
    {
        // Arrange
        UseEnabledFlag();
        var series = _fixture.CreateTitle();
        if (!createShow)
        {
            UseStoredShows(new TvShow(series)
            {
                Id = _fixture.CreateGuid(),
                Indexing = new CatalogueIndexingSource { AlwaysPromoteAsHero = alwaysPromote }
            });
        }

        var source = Source(showName: series) with { Release = DomainTestFixture.UtcDaysAgo(1) };
        var sut = _mocker.CreateInstance<CatalogueKindSubmitter>();

        // Act
        await sut.TrySubmit(Categorised(source), TvOptions(source.Url));

        // Assert
        var episode = _episodes.Should().ContainSingle().Subject;
        _shows.Should().HaveCount(createShow ? 1 : 0);
        VerifyHeroPromoted(episode.Id, expectPromoted);
    }

    [Fact(DisplayName =
        "The classifier submit measures the hero week window with the injected TimeProvider, so a report released a " +
        "day before that clock is promoted even though it is weeks old by the wall clock.")]
    public async Task news_create_hero_window_uses_time_provider()
    {
        // Arrange
        UseEnabledFlag();
        _mocker.Use<TimeProvider>(new FixedTimeProvider(DomainTestFixture.UtcDaysAgo(30)));
        var source = Source(showName: _fixture.CreateTitle()) with { Release = DomainTestFixture.UtcDaysAgo(31) };
        var sut = _mocker.CreateInstance<CatalogueKindSubmitter>();

        // Act
        await sut.TrySubmit(Categorised(source), NewsOptions(source.Url!));

        // Assert
        var report = _reports.Should().ContainSingle().Subject;
        VerifyHeroPromoted(report.Id, expectPromoted: true);
    }

    [Fact(DisplayName =
        "A dry-run news submit creates nothing and promotes no hero, because nothing was stored.")]
    public async Task news_dry_run_does_not_promote_hero()
    {
        // Arrange
        UseEnabledFlag();
        var source = Source(showName: _fixture.CreateTitle()) with { Release = DomainTestFixture.UtcDaysAgo(1) };
        var sut = _mocker.CreateInstance<CatalogueKindSubmitter>();

        // Act
        await sut.TrySubmit(Categorised(source), NewsOptions(source.Url!) with { PersistToDatabase = false });

        // Assert
        _reports.Should().BeEmpty();
        _mocker.GetMock<IHeroEpisodePromoter>().Verify(
            x => x.PromoteAsync(It.IsAny<IReadOnlyList<Guid>>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact(DisplayName =
        "When the same film URL is submitted again, including a different paste that canonicalizes " +
        "to the stored service link, submit returns that Film and does not insert another.")]
    public async Task second_film_url_does_not_insert_another_film()
    {
        // Arrange
        UseEnabledFlag();
        var (firstUrl, secondUrl, canonical) = TwoUrlsForSameFilm();
        var source = FilmSource(firstUrl);
        var sut = _mocker.CreateInstance<CatalogueKindSubmitter>();

        // Act
        var first = await sut.TrySubmit(Categorised(source), FilmOptions(firstUrl));
        var second = await sut.TrySubmit(Categorised(FilmSource(secondUrl, source.Title)), FilmOptions(secondUrl));

        // Assert
        first!.EpisodeResult.Should().Be(SubmitResultState.Created);
        first.PlayableId.Should().Be(_films[0].Id);
        _films.Should().ContainSingle();
        _films[0].Services![StreamingServiceWire.ToKey(StreamingService.Tubi)].Url.Should().Be(canonical);
        canonical.Should().NotBe(firstUrl);
        canonical.Should().NotBe(secondUrl);
        second!.EpisodeResult.Should().Be(SubmitResultState.EpisodeAlreadyExists);
        second.ContentKind.Should().Be(SubmitClassification.Film);
        second.PlayableId.Should().Be(_films[0].Id);
        _films.Should().ContainSingle();
    }

    [Fact(DisplayName =
        "When the same Netflix film is submitted as us, gb and country-less /title/ URLs, submit stores one Film " +
        "under the canonical title URL and returns it for the later pastes (#1517).")]
    public async Task netflix_country_title_urls_do_not_insert_another_film()
    {
        // Arrange
        UseEnabledFlag();
        var id = _fixture.CreateAppleId();
        var us = new Uri($"https://www.netflix.com/us/title/{id}");
        var gb = new Uri($"https://www.netflix.com/gb/title/{id}");
        var bare = new Uri($"https://www.netflix.com/title/{id}");
        var title = _fixture.CreateTitle();
        ResolvedNonPodcastServiceItem NetflixFilm(Uri url) =>
            Source() with { Url = url, Title = title, MadeAsFilm = true, ShowName = null };
        var sut = _mocker.CreateInstance<CatalogueKindSubmitter>();

        // Act
        var first = await sut.TrySubmit(Categorised(NetflixFilm(us)), FilmOptions(us));
        var second = await sut.TrySubmit(Categorised(NetflixFilm(gb)), FilmOptions(gb));
        var third = await sut.TrySubmit(Categorised(NetflixFilm(bare)), FilmOptions(bare));

        // Assert
        first!.EpisodeResult.Should().Be(SubmitResultState.Created);
        _films.Should().ContainSingle();
        _films[0].Services![StreamingServiceWire.ToKey(StreamingService.Netflix)].Url.Should().Be(bare);
        second!.EpisodeResult.Should().Be(SubmitResultState.EpisodeAlreadyExists);
        second.PlayableId.Should().Be(_films[0].Id);
        third!.EpisodeResult.Should().Be(SubmitResultState.EpisodeAlreadyExists);
        third.PlayableId.Should().Be(_films[0].Id);
        _films.Should().ContainSingle();
    }

    [Theory(DisplayName =
        "When a Netflix film is already stored under a legacy country-prefixed /title/ URL, a later us or bare paste " +
        "of the same title id returns that film and does not insert another (#1517).")]
    [InlineData("us")]
    [InlineData("")]
    public async Task netflix_legacy_country_stored_film_is_found(string pastedCountry)
    {
        // Arrange
        UseEnabledFlag();
        var id = _fixture.CreateAppleId();
        var legacy = new Uri($"https://www.netflix.com/gb/title/{id}");
        var existing = new Film(_fixture.CreateTitle())
        {
            Services = new Dictionary<string, ServiceLink>
            {
                [StreamingServiceWire.ToKey(StreamingService.Netflix)] = new() { Url = legacy }
            }
        };
        _films.Add(existing);
        var pasted = new Uri(pastedCountry.Length == 0
            ? $"https://www.netflix.com/title/{id}"
            : $"https://www.netflix.com/{pastedCountry}/title/{id}");
        var source = Source() with { Url = pasted, MadeAsFilm = true, ShowName = null };
        var sut = _mocker.CreateInstance<CatalogueKindSubmitter>();

        // Act
        var result = await sut.TrySubmit(Categorised(source), FilmOptions(pasted));

        // Assert
        result!.EpisodeResult.Should().Be(SubmitResultState.EpisodeAlreadyExists);
        result.ContentKind.Should().Be(SubmitClassification.Film);
        result.PlayableId.Should().Be(existing.Id);
        _films.Should().ContainSingle();
    }

    [Fact(DisplayName =
        "A stored Netflix film with a different title id is not matched by the legacy country lookup, " +
        "so a new Netflix title still creates its own Film (#1517).")]
    public async Task netflix_legacy_lookup_ignores_other_title_ids()
    {
        // Arrange
        UseEnabledFlag();
        var other = new Film(_fixture.CreateTitle())
        {
            Services = new Dictionary<string, ServiceLink>
            {
                [StreamingServiceWire.ToKey(StreamingService.Netflix)] =
                    new() { Url = new Uri($"https://www.netflix.com/gb/title/{_fixture.CreateAppleId()}") }
            }
        };
        _films.Add(other);
        var pasted = new Uri($"https://www.netflix.com/us/title/{_fixture.CreateAppleId()}");
        var source = Source() with { Url = pasted, MadeAsFilm = true, ShowName = null };
        var sut = _mocker.CreateInstance<CatalogueKindSubmitter>();

        // Act
        var result = await sut.TrySubmit(Categorised(source), FilmOptions(pasted));

        // Assert
        result!.EpisodeResult.Should().Be(SubmitResultState.Created);
        _films.Should().HaveCount(2);
    }

    [Fact(DisplayName =
        "When the same TvShow episode URL is submitted again, submit returns that episode " +
        "and does not insert another TvShow episode.")]
    public async Task second_tv_episode_url_does_not_insert_another_episode()
    {
        // Arrange
        UseEnabledFlag();
        var series = _fixture.CreateTitle();
        var (firstUrl, secondUrl, _) = TwoUrlsForSameSeries();
        var sut = _mocker.CreateInstance<CatalogueKindSubmitter>();

        // Act
        var first = await sut.TrySubmit(Categorised(SeriesSource(firstUrl, series)), TvOptions(firstUrl));
        var second = await sut.TrySubmit(Categorised(SeriesSource(secondUrl, series)), TvOptions(secondUrl));

        // Assert
        first!.PlayableId.Should().Be(_episodes[0].Id);
        second!.EpisodeResult.Should().Be(SubmitResultState.EpisodeAlreadyExists);
        second.ContentKind.Should().Be(SubmitClassification.TvShowEpisode);
        second.PlayableId.Should().Be(_episodes[0].Id);
        _episodes.Should().ContainSingle();
        _shows.Should().ContainSingle();
    }

    [Fact(DisplayName =
        "When the same news URL is submitted again, submit returns that NewsReport " +
        "and does not insert another report.")]
    public async Task second_news_url_does_not_insert_another_report()
    {
        // Arrange
        UseEnabledFlag();
        var outlet = _fixture.CreateTitle();
        var (firstUrl, secondUrl, _) = TwoUrlsForSameFilm();
        var sut = _mocker.CreateInstance<CatalogueKindSubmitter>();

        // Act
        var first = await sut.TrySubmit(Categorised(OutletSource(firstUrl, outlet)), NewsOptions(firstUrl));
        var second = await sut.TrySubmit(Categorised(OutletSource(secondUrl, outlet)), NewsOptions(secondUrl));

        // Assert
        first!.PlayableId.Should().Be(_reports[0].Id);
        second!.EpisodeResult.Should().Be(SubmitResultState.EpisodeAlreadyExists);
        second.ContentKind.Should().Be(SubmitClassification.NewsReport);
        second.PlayableId.Should().Be(_reports[0].Id);
        _reports.Should().ContainSingle();
    }

    [Fact(DisplayName =
        "When one TvShow already has the series name, submit reuses that show " +
        "and does not save the TvShow again.")]
    public async Task one_existing_tv_show_is_reused()
    {
        // Arrange
        UseEnabledFlag();
        var series = _fixture.CreateTitle();
        var existing = new TvShow(series);
        UseStoredShows(existing);
        var source = SeriesSource(TubiMovieUrl(), series);
        var sut = _mocker.CreateInstance<CatalogueKindSubmitter>();

        // Act
        var result = await sut.TrySubmit(Categorised(source), TvOptions(source.Url!));

        // Assert
        result!.EpisodeResult.Should().Be(SubmitResultState.Created);
        result.PodcastResult.Should().Be(SubmitResultState.None);
        _shows.Should().BeEmpty();
        _episodes.Should().ContainSingle();
        _episodes[0].TvShowId.Should().Be(existing.Id);
        _episodes[0].TvShowName.Should().Be(existing.Name);
    }

    [Fact(DisplayName =
        "When submit fills missing identity ids on an existing TvShow, it writes them onto the freshly read show with an ETag-guarded update and never upserts the show it read earlier, so a trailer attached since that read is kept (RPP #1412).")]
    public async Task existing_tv_show_identity_enrich_keeps_a_trailer_attached_since_the_read()
    {
        // Arrange
        UseEnabledFlag();
        var series = _fixture.CreateTitle();
        var tmdbId = (int)(_fixture.CreateAppleId() % 1_000_000_000L) + 1;
        var existing = new TvShow(series);
        UseStoredShows(existing);
        var trailer = new TvShowTrailer
        {
            Id = _fixture.CreateGuid(),
            Title = _fixture.CreateTitle(),
            Url = new Uri($"https://www.youtube.com/watch?v={_fixture.CreateYouTubeId()}"),
            Length = _fixture.CreateDuration()
        };
        var freshlyRead = new TvShow(series) { Id = existing.Id, Trailers = [trailer] };
        _mocker.GetMock<ICatalogueIdentityEnricher>()
            .Setup(x => x.ResolveTvShowEpisodeAsync(
                It.IsAny<TvShow>(),
                It.IsAny<string>(),
                It.IsAny<CatalogueIdentityChoice>(),
                It.IsAny<string?>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(CatalogueIdentityAdmission.Proceed(
                null, new CatalogueAuthorityIds(null, tmdbId, null)));
        _mocker.GetMock<ICatalogueIdentityEnricher>()
            .Setup(x => x.ApplyMissing(It.IsAny<ITvCanonical>(), It.IsAny<CatalogueAuthorityIds?>()))
            .Returns((ITvCanonical document, CatalogueAuthorityIds? ids) => ids?.FillMissing(document) ?? false);
        _mocker.GetMock<ITvShowRepository>()
            .Setup(x => x.Update(existing.Id, It.IsAny<Func<TvShow, bool>>()))
            .Returns<Guid, Func<TvShow, bool>>((_, mutate) =>
            {
                mutate(freshlyRead);
                return Task.FromResult<TvShow?>(freshlyRead);
            });
        var source = SeriesSource(TubiMovieUrl(), series);
        var sut = _mocker.CreateInstance<CatalogueKindSubmitter>();

        // Act
        var result = await sut.TrySubmit(Categorised(source), TvOptions(source.Url!));

        // Assert
        result!.EpisodeResult.Should().Be(SubmitResultState.Created);
        freshlyRead.TmdbId.Should().Be(tmdbId);
        freshlyRead.Trailers.Should().ContainSingle().Which.Id.Should().Be(trailer.Id);
        _mocker.GetMock<ITvShowRepository>().Verify(x => x.Save(It.IsAny<TvShow>()), Times.Never);
    }

    [Fact(DisplayName =
        "A Discovery+ episode whose OG show name differs from an existing sibling still attaches to that TvShow " +
        "when the Discovery+ show UUID matches a stored episode service URL, so siblings do not mint duplicate series (#1587).")]
    public async Task discoveryplus_episode_attaches_by_show_uuid_when_names_differ()
    {
        // Arrange
        UseEnabledFlag();
        var showId = _fixture.CreateGuid();
        var storedEpisodeId = _fixture.CreateGuid();
        var newEpisodeId = _fixture.CreateGuid();
        var existing = new TvShow(_fixture.CreateTitle()) { Id = _fixture.CreateGuid() };
        var storedUrl = new Uri(
            $"https://www.discoveryplus.com/show/{showId}/s1/e1-slug/{storedEpisodeId}");
        var newUrl = new Uri(
            $"https://www.discoveryplus.com/show/{showId}/s1/e2-slug/{newEpisodeId}");
        var serviceKey = StreamingServiceWire.ToKey(StreamingService.DiscoveryPlus);
        _episodes.Add(new TvShowEpisode(_fixture.CreateTitle())
        {
            Id = _fixture.CreateGuid(),
            TvShowId = existing.Id,
            TvShowName = existing.Name,
            Services = new Dictionary<string, ServiceLink>
            {
                [serviceKey] = new() { Url = storedUrl }
            }
        });
        _mocker.GetMock<ITvShowRepository>()
            .Setup(x => x.GetBy(It.IsAny<Expression<Func<TvShow, bool>>>()))
            .ReturnsAsync((Expression<Func<TvShow, bool>> predicate) =>
                new[] { existing }.FirstOrDefault(predicate.Compile()));
        // Different submitted name would create a second series without UUID attach.
        var source = new ResolvedNonPodcastServiceItem(
            StreamingService.DiscoveryPlus,
            Url: newUrl,
            Title: _fixture.CreateTitle(),
            Description: _fixture.Create<string>(),
            ShowName: _fixture.CreateTitle());
        var sut = _mocker.CreateInstance<CatalogueKindSubmitter>();

        // Act
        var result = await sut.TrySubmit(Categorised(source), TvOptions(newUrl));

        // Assert
        result!.EpisodeResult.Should().Be(SubmitResultState.Created);
        result.PodcastResult.Should().Be(SubmitResultState.None);
        _shows.Should().BeEmpty();
        _episodes.Should().HaveCount(2);
        _episodes[1].TvShowId.Should().Be(existing.Id);
        _episodes[1].TvShowName.Should().Be(existing.Name);
        _episodes[1].Services![serviceKey].Url.Should().Be(newUrl);
    }

    [Fact(DisplayName =
        "When two TvShows already hold Discovery+ episodes for the same show UUID, submit refuses UUID attach " +
        "and does not write a TvShow episode, because the parent is ambiguous (#1587).")]
    public async Task discoveryplus_show_uuid_with_two_tvshows_is_ambiguous()
    {
        // Arrange
        UseEnabledFlag();
        var showId = _fixture.CreateGuid();
        var first = new TvShow(_fixture.CreateTitle()) { Id = _fixture.CreateGuid() };
        var second = new TvShow(_fixture.CreateTitle()) { Id = _fixture.CreateGuid() };
        var serviceKey = StreamingServiceWire.ToKey(StreamingService.DiscoveryPlus);
        _episodes.Add(new TvShowEpisode(_fixture.CreateTitle())
        {
            Id = _fixture.CreateGuid(),
            TvShowId = first.Id,
            TvShowName = first.Name,
            Services = new Dictionary<string, ServiceLink>
            {
                [serviceKey] = new()
                {
                    Url = new Uri(
                        $"https://www.discoveryplus.com/show/{showId}/s1/e1-slug/{_fixture.CreateGuid()}")
                }
            }
        });
        _episodes.Add(new TvShowEpisode(_fixture.CreateTitle())
        {
            Id = _fixture.CreateGuid(),
            TvShowId = second.Id,
            TvShowName = second.Name,
            Services = new Dictionary<string, ServiceLink>
            {
                [serviceKey] = new()
                {
                    Url = new Uri(
                        $"https://www.discoveryplus.com/show/{showId}/s1/e2-slug/{_fixture.CreateGuid()}")
                }
            }
        });
        _mocker.GetMock<ITvShowRepository>()
            .Setup(x => x.GetBy(It.IsAny<Expression<Func<TvShow, bool>>>()))
            .ReturnsAsync((Expression<Func<TvShow, bool>> predicate) =>
                new[] { first, second }.FirstOrDefault(predicate.Compile()));
        var submittedName = _fixture.CreateTitle();
        var newUrl = new Uri(
            $"https://www.discoveryplus.com/show/{showId}/s1/e3-slug/{_fixture.CreateGuid()}");
        var source = new ResolvedNonPodcastServiceItem(
            StreamingService.DiscoveryPlus,
            Url: newUrl,
            Title: _fixture.CreateTitle(),
            Description: _fixture.Create<string>(),
            ShowName: submittedName);
        var sut = _mocker.CreateInstance<CatalogueKindSubmitter>();
        var episodeCountBefore = _episodes.Count;

        // Act
        var act = () => sut.TrySubmit(Categorised(source), TvOptions(newUrl));

        // Assert
        var ex = await act.Should().ThrowAsync<AmbiguousParentNameException>();
        ex.Which.ContentKind.Should().Be(SubmitClassification.TvShowEpisode);
        ex.Which.ParentName.Should().Be(submittedName);
        ex.Which.ParentIds.Should().BeEquivalentTo([first.Id, second.Id]);
        _episodes.Should().HaveCount(episodeCountBefore);
        _shows.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "Submitting a Discovery+ episode UUID URL stores the Max sibling URL as well, " +
        "with the scraped image only on discoveryPlus, because the hosts share WBD catalogue GUIDs.")]
    public async Task discoveryplus_create_stores_max_sibling_url_without_image()
    {
        // Arrange
        UseEnabledFlag();
        var showId = _fixture.CreateGuid();
        var episodeId = _fixture.CreateGuid();
        var slug = _fixture.CreateYouTubeId();
        var url = new Uri($"https://www.discoveryplus.com/show/{showId}/s1/e1-{slug}/{episodeId}");
        var poster = new Uri($"https://example.com/{_fixture.CreateYouTubeId()}.jpg");
        var series = _fixture.CreateTitle();
        var source = new ResolvedNonPodcastServiceItem(
            StreamingService.DiscoveryPlus,
            Url: url,
            Title: _fixture.CreateTitle(),
            Description: _fixture.Create<string>(),
            ShowName: series,
            Image: poster);
        var sut = _mocker.CreateInstance<CatalogueKindSubmitter>();

        // Act
        var result = await sut.TrySubmit(Categorised(source), TvOptions(url));

        // Assert
        result!.EpisodeResult.Should().Be(SubmitResultState.Created);
        _episodes.Should().ContainSingle();
        var services = _episodes[0].Services!;
        services.Should().ContainKey("discoveryPlus");
        services.Should().ContainKey("hboMax");
        services["discoveryPlus"].Url.Should().Be(url);
        services["discoveryPlus"].Image.Should().Be(poster);
        services["hboMax"].Url.Should().Be(
            new Uri($"https://www.max.com/show/{showId}/s1/e1-{slug}/{episodeId}"));
        services["hboMax"].Image.Should().BeNull();
    }

    [Fact(DisplayName =
        "A TV episode submit does not store a Discovery+ / HBO Max sibling link whose page does not exist.")]
    public async Task tv_submit_omits_sibling_without_a_page()
    {
        // Arrange
        UseEnabledFlag();
        _mocker.GetMock<IWbdSiblingLinkResolver>()
            .Setup(x => x.Find(It.IsAny<StreamingService>(), It.IsAny<Uri>()))
            .ReturnsAsync((WbdSiblingLink?)null);
        var url = new Uri(
            $"https://www.hbomax.com/show/{_fixture.CreateGuid()}/s1/e1-{_fixture.CreateYouTubeId()}/{_fixture.CreateGuid()}");
        var source = new ResolvedNonPodcastServiceItem(
            StreamingService.HboMax,
            Url: url,
            Title: _fixture.CreateTitle(),
            Description: _fixture.Create<string>(),
            ShowName: _fixture.CreateTitle());
        var sut = _mocker.CreateInstance<CatalogueKindSubmitter>();

        // Act
        await sut.TrySubmit(Categorised(source), TvOptions(url));

        // Assert
        _episodes.Should().ContainSingle().Which.Services!.Keys.Should().Equal("hboMax");
    }

    [Fact(DisplayName =
        "Submitting a Max episode URL for a TV episode that already holds only the Discovery+ sibling " +
        "enriches hboMax on that episode, returns CatalogueSearchSource for immediate indexing, " +
        "and does not create a second playable.")]
    public async Task max_submit_enriches_existing_discoveryplus_sibling()
    {
        // Arrange
        UseEnabledFlag();
        var showId = _fixture.CreateGuid();
        var episodeId = _fixture.CreateGuid();
        var slug = _fixture.CreateYouTubeId();
        var discoveryUrl = new Uri(
            $"https://www.discoveryplus.com/show/{showId}/s1/e1-{slug}/{episodeId}");
        var maxUrl = new Uri($"https://www.max.com/show/{showId}/s1/e1-{slug}/{episodeId}");
        var existingShow = new TvShow(_fixture.CreateTitle()) { Id = _fixture.CreateGuid() };
        var existingEpisode = new TvShowEpisode(_fixture.CreateTitle())
        {
            Id = _fixture.CreateGuid(),
            TvShowId = existingShow.Id,
            TvShowName = existingShow.Name,
            Services = new Dictionary<string, ServiceLink>
            {
                [StreamingServiceWire.ToKey(StreamingService.DiscoveryPlus)] =
                    new() { Url = discoveryUrl }
            }
        };
        _episodes.Add(existingEpisode);
        _mocker.GetMock<ITvShowRepository>()
            .Setup(x => x.GetTvShow(existingShow.Id))
            .ReturnsAsync(existingShow);
        var source = new ResolvedNonPodcastServiceItem(
            StreamingService.HboMax,
            Url: maxUrl,
            Title: _fixture.CreateTitle(),
            Description: _fixture.Create<string>(),
            ShowName: existingShow.Name,
            Image: new Uri($"https://example.com/{_fixture.CreateYouTubeId()}.jpg"));
        var sut = _mocker.CreateInstance<CatalogueKindSubmitter>();

        // Act
        var result = await sut.TrySubmit(Categorised(source), TvOptions(maxUrl));

        // Assert
        result!.EpisodeResult.Should().Be(SubmitResultState.Enriched);
        result.PlayableId.Should().Be(existingEpisode.Id);
        result.CatalogueSearchSource.Should().NotBeNull();
        _episodes.Should().ContainSingle();
        existingEpisode.Services.Should().ContainKey("hboMax");
        existingEpisode.Services!["hboMax"].Url.Should().Be(maxUrl);
        existingEpisode.Services["hboMax"].Image.Should().Be(source.Image);
        existingEpisode.Services["discoveryPlus"].Url.Should().Be(discoveryUrl);
    }

    [Fact(DisplayName =
        "When one TvShow matches the series name ignoring case, submit reuses that show " +
        "and does not create a second parent.")]
    public async Task tv_show_name_match_ignores_case()
    {
        // Arrange
        UseEnabledFlag();
        var storedName = _fixture.CreateTitle();
        var submittedName = DifferentCasing(storedName);
        var existing = new TvShow(storedName);
        UseStoredShows(existing);
        var source = SeriesSource(TubiMovieUrl(), submittedName);
        var sut = _mocker.CreateInstance<CatalogueKindSubmitter>();

        // Act
        var result = await sut.TrySubmit(Categorised(source), TvOptions(source.Url!));

        // Assert
        submittedName.Should().NotBe(storedName);
        result!.PodcastResult.Should().Be(SubmitResultState.None);
        _shows.Should().BeEmpty();
        _episodes.Should().ContainSingle();
        _episodes[0].TvShowId.Should().Be(existing.Id);
    }

    [Fact(DisplayName =
        "When several TvShows share a series name apart from case, submit refuses to attach " +
        "and does not write a TvShow episode.")]
    public async Task case_variants_of_one_series_name_are_ambiguous()
    {
        // Arrange
        UseEnabledFlag();
        var basis = _fixture.CreateTitle().ToLowerInvariant();
        var mixed = MixCasing(basis);
        UseStoredShows(new TvShow(basis), new TvShow(basis.ToUpperInvariant()));
        var source = SeriesSource(TubiMovieUrl(), mixed);
        var sut = _mocker.CreateInstance<CatalogueKindSubmitter>();

        // Act
        var act = () => sut.TrySubmit(Categorised(source), TvOptions(source.Url!));

        // Assert
        var ex = await act.Should().ThrowAsync<AmbiguousParentNameException>();
        ex.Which.ContentKind.Should().Be(SubmitClassification.TvShowEpisode);
        ex.Which.ParentName.Should().Be(mixed);
        ex.Which.ParentIds.Should().HaveCount(2);
        _episodes.Should().BeEmpty();
        _shows.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "When an exact series name has a case-variant sibling stored, submit refuses to attach " +
        "and does not write a TvShow episode, because both parents still match.")]
    public async Task exact_series_name_with_a_case_variant_sibling_is_ambiguous()
    {
        // Arrange
        UseEnabledFlag();
        var exactName = _fixture.CreateTitle();
        var siblingName = DifferentCasing(exactName);
        var exact = new TvShow(exactName);
        var sibling = new TvShow(siblingName);
        UseStoredShows(exact, sibling);
        var source = SeriesSource(TubiMovieUrl(), exactName);
        var sut = _mocker.CreateInstance<CatalogueKindSubmitter>();

        // Act
        var act = () => sut.TrySubmit(Categorised(source), TvOptions(source.Url!));

        // Assert
        siblingName.Should().NotBe(exactName);
        var ex = await act.Should().ThrowAsync<AmbiguousParentNameException>();
        ex.Which.ContentKind.Should().Be(SubmitClassification.TvShowEpisode);
        ex.Which.ParentName.Should().Be(exactName);
        ex.Which.ParentIds.Should().BeEquivalentTo([exact.Id, sibling.Id]);
        _episodes.Should().BeEmpty();
        _shows.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "When a TV submit has a platform publisher but no series name, submit does not create " +
        "a TvShow named after that publisher.")]
    public async Task tv_submit_without_a_series_name_does_not_use_the_publisher()
    {
        // Arrange
        UseEnabledFlag();
        var publisher = _fixture.Create<string>();
        var source = FilmSource(TubiMovieUrl()) with { Publisher = publisher, ShowName = null };
        var sut = _mocker.CreateInstance<CatalogueKindSubmitter>();

        // Act
        var act = () => sut.TrySubmit(Categorised(source), TvOptions(source.Url!));

        // Assert
        await act.Should().ThrowAsync<InvalidOperationException>();
        _shows.Should().BeEmpty();
        _episodes.Should().BeEmpty();
        _shows.Should().NotContain(show => show.Name == publisher);
    }

    [Fact(DisplayName =
        "When a news submit has a scraped outlet name and no series name, submit stores that outlet " +
        "as the NewsOrganisation.")]
    public async Task news_submit_uses_the_scraped_outlet_name()
    {
        // Arrange
        UseEnabledFlag();
        var outlet = _fixture.Create<string>();
        var source = FilmSource(TubiMovieUrl()) with { Publisher = outlet, ShowName = null };
        var sut = _mocker.CreateInstance<CatalogueKindSubmitter>();

        // Act
        var result = await sut.TrySubmit(Categorised(source), NewsOptions(source.Url!));

        // Assert
        result!.ContentKind.Should().Be(SubmitClassification.NewsReport);
        _organisations.Should().ContainSingle();
        _organisations[0].Name.Should().Be(outlet);
        _reports.Should().ContainSingle();
    }

    [Fact(DisplayName =
        "When the submit content-type flag is on, a Netflix catalogue /title/ URL is rejected as a TvShow episode " +
        "with a series-page message and writes neither a Film nor a TvShow episode.")]
    public async Task netflix_title_hub_is_a_reject_and_writes_nothing()
    {
        // Arrange
        UseEnabledFlag();
        var url = new Uri($"https://www.netflix.com/title/{_fixture.CreateAppleId()}");
        var item = new CategorisedItem(null, null, null, null, null, null, null, Service.Other);
        var signals = SubmitContentClassifier.FromSubmission(url, item);
        var sut = _mocker.CreateInstance<CatalogueKindSubmitter>();

        // Act
        var result = await sut.TrySubmit(
            item,
            new SubmitOptions(null, MatchOtherServices: false, PersistToDatabase: true, ClassificationSignals: signals));

        // Assert
        result.Should().NotBeNull();
        result!.Rejected.Should().BeTrue();
        result.RequiresCurator.Should().BeFalse();
        result.ContentKind.Should().Be(SubmitClassification.TvShowEpisode);
        result.RejectionMessage.Should().Be(NetflixSeriesHubSubmitRejection.Message);
        result.PlayableId.Should().BeNull();
        _films.Should().BeEmpty();
        _episodes.Should().BeEmpty();
        _reports.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "When the submit content-type flag is on, a Netflix /title/ URL scraped as a Movie writes a Film " +
        "and is not rejected, because a film's title page is the film itself (#1517).")]
    public async Task netflix_title_film_writes_a_film()
    {
        // Arrange
        UseEnabledFlag();
        var url = new Uri($"https://www.netflix.com/us/title/{_fixture.CreateAppleId()}");
        var source = Source() with { Url = url, MadeAsFilm = true, ShowName = null };
        var item = Categorised(source);
        var signals = SubmitContentClassifier.FromSubmission(url, item);
        var sut = _mocker.CreateInstance<CatalogueKindSubmitter>();

        // Act
        var result = await sut.TrySubmit(
            item,
            new SubmitOptions(null, MatchOtherServices: false, PersistToDatabase: true, ClassificationSignals: signals));

        // Assert
        result.Should().NotBeNull();
        result!.Rejected.Should().BeFalse();
        result.ContentKind.Should().Be(SubmitClassification.Film);
        result.EpisodeResult.Should().Be(SubmitResultState.Created);
        _films.Should().ContainSingle();
        result.PlayableId.Should().Be(_films[0].Id);
        _films[0].Services.Should().ContainKey("netflix");
        _episodes.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "When the submit content-type flag is on, an unconfirmed Vimeo URL requires a curator " +
        "and writes no playable, so the client can tell a hold from an empty success.")]
    public async Task unconfirmed_vimeo_requires_a_curator_and_writes_nothing()
    {
        // Arrange
        UseEnabledFlag();
        var url = new Uri($"https://vimeo.com/{_fixture.CreateAppleId()}");
        var item = new CategorisedItem(null, null, null, null, null, null, null, Service.Other);
        var signals = SubmitContentClassifier.FromSubmission(url, item);
        var sut = _mocker.CreateInstance<CatalogueKindSubmitter>();

        // Act
        var result = await sut.TrySubmit(
            item,
            new SubmitOptions(null, MatchOtherServices: false, PersistToDatabase: true, ClassificationSignals: signals));

        // Assert
        result.Should().NotBeNull();
        result!.RequiresCurator.Should().BeTrue();
        result.Rejected.Should().BeFalse();
        result.ContentKind.Should().Be(SubmitClassification.Episode);
        _films.Should().BeEmpty();
        _episodes.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "When the submit content-type flag is on, a BBC /news/ URL is a NewsReport hint, " +
        "writes no podcast playable, and does not throw.")]
    public async Task bbc_news_url_is_unpersisted_and_does_not_throw()
    {
        // Arrange
        UseEnabledFlag();
        var url = new Uri($"https://www.bbc.co.uk/news/{_fixture.CreateGuid():N}");
        var item = new CategorisedItem(null, null, null, null, null, null, null, Service.Other);
        var signals = SubmitContentClassifier.FromSubmission(url, item);
        var sut = _mocker.CreateInstance<CatalogueKindSubmitter>();

        // Act
        var result = await sut.TrySubmit(
            item,
            new SubmitOptions(null, MatchOtherServices: false, PersistToDatabase: true, ClassificationSignals: signals));

        // Assert
        result.Should().NotBeNull();
        result!.ContentKind.Should().Be(SubmitClassification.NewsReport);
        result.Rejected.Should().BeFalse();
        result.RequiresCurator.Should().BeFalse();
        result.Episode.Should().BeNull();
        result.Podcast.Should().BeNull();
        result.PlayableId.Should().BeNull();
        _films.Should().BeEmpty();
        _reports.Should().BeEmpty();
        _episodes.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "When an iPlayer episode URL has a scraped series name and no matching podcast, " +
        "submit writes a TvShow and TvShowEpisode, because iPlayer is television catalogue.")]
    public async Task iplayer_series_without_a_matching_podcast_writes_a_tv_show()
    {
        // Arrange
        UseEnabledFlag();
        var series = _fixture.CreateTitle();
        var url = new Uri($"https://www.bbc.co.uk/iplayer/episode/{_fixture.CreateYouTubeId()}");
        var source = new ResolvedNonPodcastServiceItem(
            StreamingService.BbcIplayer,
            Url: url,
            Title: _fixture.CreateTitle(),
            Description: _fixture.Create<string>(),
            ShowName: series);
        var sut = _mocker.CreateInstance<CatalogueKindSubmitter>();

        // Act
        var result = await sut.TrySubmit(Categorised(source), TvOptions(url));

        // Assert
        result!.EpisodeResult.Should().Be(SubmitResultState.Created);
        result.ContentKind.Should().Be(SubmitClassification.TvShowEpisode);
        _shows.Should().ContainSingle();
        _shows[0].Name.Should().Be(series);
        _episodes.Should().ContainSingle();
        _episodes[0].TvShowId.Should().Be(_shows[0].Id);
        _films.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "When an iPlayer submit scrapes a network publisher and creates a new TvShow, " +
        "the show stores that publisher so the curator Meta field is not left blank.")]
    public async Task iplayer_create_sets_tv_show_publisher_from_scrape()
    {
        // Arrange
        UseEnabledFlag();
        var series = _fixture.CreateTitle();
        var publisher = _fixture.Create<string>();
        var url = new Uri($"https://www.bbc.co.uk/iplayer/episode/{_fixture.CreateYouTubeId()}");
        var source = new ResolvedNonPodcastServiceItem(
            StreamingService.BbcIplayer,
            Url: url,
            Title: _fixture.CreateTitle(),
            Description: _fixture.Create<string>(),
            Publisher: publisher,
            ShowName: series);
        var sut = _mocker.CreateInstance<CatalogueKindSubmitter>();

        // Act
        var result = await sut.TrySubmit(Categorised(source), TvOptions(url));

        // Assert
        result!.EpisodeResult.Should().Be(SubmitResultState.Created);
        _shows.Should().ContainSingle();
        _shows[0].Name.Should().Be(series);
        _shows[0].PublisherName.Should().Be(publisher);
        _shows[0].ImdbId.Should().BeNull();
        _shows[0].TvdbId.Should().BeNull();
        _episodes.Should().ContainSingle();
        _episodes[0].ImdbId.Should().BeNull();
        _episodes[0].TvdbId.Should().BeNull();
    }

    [Fact(DisplayName =
        "When a kind-classified TV submit creates a TvShowEpisode, the result carries a " +
        "CatalogueSearchSource keyed by the playable id so the host indexes it immediately.")]
    public async Task tv_create_returns_catalogue_search_source_for_immediate_index()
    {
        // Arrange
        UseEnabledFlag();
        var series = _fixture.CreateTitle();
        var source = Source(showName: series);
        var sut = _mocker.CreateInstance<CatalogueKindSubmitter>();

        // Act
        var result = await sut.TrySubmit(Categorised(source), TvOptions(source.Url!));

        // Assert
        result!.CatalogueSearchSource.Should().NotBeNull();
        result.CatalogueSearchSource!.Kind.Should().Be(CatalogueParentKind.TvShow);
        result.CatalogueSearchSource.Parent.Id.Should().Be(_shows[0].Id);
        result.CatalogueSearchSource.Parent.Name.Should().Be(series);
        result.CatalogueSearchSource.Episode.Id.Should().Be(_episodes[0].Id);
        result.CatalogueSearchSource.Episode.Title.Should().Be(source.Title);
        result.PlayableId.Should().Be(_episodes[0].Id);
    }

    [Fact(DisplayName =
        "When a kind-classified news submit creates a NewsReport, the result carries a " +
        "CatalogueSearchSource keyed by the playable id so the host indexes it immediately.")]
    public async Task news_create_returns_catalogue_search_source_for_immediate_index()
    {
        // Arrange
        UseEnabledFlag();
        var organisation = _fixture.CreateTitle();
        var source = Source(showName: organisation);
        var sut = _mocker.CreateInstance<CatalogueKindSubmitter>();

        // Act
        var result = await sut.TrySubmit(Categorised(source), NewsOptions(source.Url!));

        // Assert
        result!.CatalogueSearchSource.Should().NotBeNull();
        result.CatalogueSearchSource!.Kind.Should().Be(CatalogueParentKind.NewsOrganisation);
        result.CatalogueSearchSource.Parent.Id.Should().Be(_organisations[0].Id);
        result.CatalogueSearchSource.Episode.Id.Should().Be(_reports[0].Id);
        result.PlayableId.Should().Be(_reports[0].Id);
    }

    [Fact(DisplayName =
        "When submit already resolved a matching podcast, a film URL still writes a Film, " +
        "because a unique podcast name must not swallow a standalone film.")]
    public async Task matching_podcast_still_writes_a_film()
    {
        // Arrange
        UseEnabledFlag();
        var podcast = _fixture.CreatePodcast();
        var source = FilmSource(TubiMovieUrl());
        var item = new CategorisedItem(podcast, null, null, null, null, null, source, Service.Other);
        var sut = _mocker.CreateInstance<CatalogueKindSubmitter>();

        // Act
        var result = await sut.TrySubmit(item, FilmOptions(source.Url));

        // Assert
        result!.ContentKind.Should().Be(SubmitClassification.Film);
        result.EpisodeResult.Should().Be(SubmitResultState.Created);
        _films.Should().ContainSingle();
        _films[0].Name.Should().Be(source.Title);
        _shows.Should().BeEmpty();
        _episodes.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "When submit already resolved a matching podcast, a news URL still writes a NewsReport, " +
        "because a unique podcast name must not swallow news.")]
    public async Task matching_podcast_still_writes_a_news_report()
    {
        // Arrange
        UseEnabledFlag();
        var podcast = _fixture.CreatePodcast();
        var outlet = _fixture.CreateTitle();
        var source = OutletSource(TubiMovieUrl(), outlet);
        var item = new CategorisedItem(podcast, null, null, null, null, null, source, Service.Other);
        var sut = _mocker.CreateInstance<CatalogueKindSubmitter>();

        // Act
        var result = await sut.TrySubmit(item, NewsOptions(source.Url!));

        // Assert
        result!.ContentKind.Should().Be(SubmitClassification.NewsReport);
        result.EpisodeResult.Should().Be(SubmitResultState.Created);
        _organisations.Should().ContainSingle();
        _reports.Should().ContainSingle();
        _films.Should().BeEmpty();
        _shows.Should().BeEmpty();
        _episodes.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "When submit already resolved a matching podcast, a BBC Sounds play URL with a series name " +
        "returns to the podcast path and writes no TvShow, because Sounds is audio catalogue.")]
    public async Task sounds_with_a_matching_podcast_does_not_mint_a_tv_show()
    {
        // Arrange
        UseEnabledFlag();
        var podcast = _fixture.CreatePodcast();
        var url = new Uri($"https://www.bbc.co.uk/sounds/play/{_fixture.CreateYouTubeId()}");
        var source = new ResolvedNonPodcastServiceItem(
            StreamingService.BbcSounds,
            Url: url,
            Title: _fixture.CreateTitle(),
            Description: _fixture.Create<string>(),
            ShowName: _fixture.CreateTitle());
        var item = new CategorisedItem(podcast, null, null, null, null, null, source, Service.Other);
        var sut = _mocker.CreateInstance<CatalogueKindSubmitter>();

        // Act
        var result = await sut.TrySubmit(
            item,
            new SubmitOptions(
                null,
                MatchOtherServices: false,
                PersistToDatabase: true,
                ClassificationSignals: SubmitContentClassifier.FromSubmission(url, item)));

        // Assert
        result.Should().BeNull();
        _shows.Should().BeEmpty();
        _episodes.Should().BeEmpty();
        _films.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "When a podcast Episode already stores the canonical service URL, a film or series submit " +
        "with the content-type flag on returns that Episode and writes no Film, TvShow, or NewsReport.")]
    public async Task stored_episode_blocks_a_catalogue_sibling()
    {
        // Arrange
        UseEnabledFlag();
        var podcast = _fixture.CreatePodcast();
        var (submitted, _, canonical) = TwoUrlsForSameFilm();
        var seriesName = _fixture.CreateTitle();
        var outlet = _fixture.Create<string>();
        var episode = _fixture.CreateStoredEpisode(podcast, stored =>
        {
            stored.Services = new Dictionary<string, ServiceLink>
            {
                [StreamingServiceWire.ToKey(StreamingService.Tubi)] = new() { Url = canonical }
            };
        });
        var filmSource = FilmSource(submitted);
        var seriesSource = SeriesSource(submitted, seriesName);
        var newsSource = OutletSource(submitted, outlet);
        var sut = _mocker.CreateInstance<CatalogueKindSubmitter>();

        // Act
        var film = await sut.TrySubmit(WithMatchingEpisode(episode, filmSource), FilmOptions(submitted));
        var series = await sut.TrySubmit(WithMatchingEpisode(episode, seriesSource), TvOptions(submitted));
        var news = await sut.TrySubmit(WithMatchingEpisode(episode, newsSource), NewsOptions(submitted));

        // Assert
        film!.EpisodeResult.Should().Be(SubmitResultState.EpisodeAlreadyExists);
        film.ContentKind.Should().Be(SubmitClassification.Episode);
        film.PlayableId.Should().Be(episode.Id);
        series!.ContentKind.Should().Be(SubmitClassification.Episode);
        series.PlayableId.Should().Be(episode.Id);
        series.EpisodeResult.Should().Be(SubmitResultState.EpisodeAlreadyExists);
        news!.ContentKind.Should().Be(SubmitClassification.Episode);
        news.PlayableId.Should().Be(episode.Id);
        news.EpisodeResult.Should().Be(SubmitResultState.EpisodeAlreadyExists);
        _films.Should().BeEmpty();
        _shows.Should().BeEmpty();
        _episodes.Should().BeEmpty();
        _organisations.Should().BeEmpty();
        _reports.Should().BeEmpty();
        episode.Services![StreamingServiceWire.ToKey(StreamingService.Tubi)].Url.Should().Be(canonical);
    }

    [Fact(DisplayName =
        "When submit carries Worker prefetchedMeta with madeAsFilm=true and no show name, the resolved item, " +
        "classification signals and persist all treat it as a Film, so a cached streaming film is never filed as a podcast episode.")]
    public async Task prefetched_made_as_film_is_classified_and_saved_as_film()
    {
        // Arrange
        UseEnabledFlag();
        var url = new Uri($"https://www.netflix.com/watch/{_fixture.CreateGuid():N}");
        var title = _fixture.CreateTitle();
        var prefetched = WorkerPrefetchedMeta(new
        {
            title,
            description = _fixture.Create<string>(),
            duration = "00:43:00",
            madeAsFilm = true
        });

        // Act
        var (categorised, options) = await ResolveFromPrefetched(url, prefetched);
        var classified = SubmitContentClassifier.Classify(options.ClassificationSignals!);
        var sut = _mocker.CreateInstance<CatalogueKindSubmitter>();
        var result = await sut.TrySubmit(categorised, options);

        // Assert
        categorised.ResolvedNonPodcastServiceItem!.MadeAsFilm.Should().BeTrue();
        options.ClassificationSignals!.MadeAsFilm.Should().BeTrue();
        options.ClassificationSignals.Series.Should().BeFalse();
        classified.ContentKind.Should().Be(SubmitClassification.Film);
        result.Should().NotBeNull();
        result!.EpisodeResult.Should().Be(SubmitResultState.Created);
        result.ContentKind.Should().Be(SubmitClassification.Film);
        result.Episode.Should().BeNull();
        result.Podcast.Should().BeNull();
        var film = _films.Should().ContainSingle().Subject;
        film.Name.Should().Be(title);
        result.PlayableId.Should().Be(film.Id);
        _episodes.Should().BeEmpty();
        _shows.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "When submit carries Worker prefetchedMeta for a TV episode (show name set, madeAsFilm=false), " +
        "it is still classified and saved as a TvShow episode and no Film is written.")]
    public async Task prefetched_tv_episode_with_show_name_stays_tv_show_episode()
    {
        // Arrange
        UseEnabledFlag();
        var url = new Uri($"https://www.netflix.com/watch/{_fixture.CreateGuid():N}");
        var showName = _fixture.CreateTitle();
        var prefetched = WorkerPrefetchedMeta(new
        {
            title = _fixture.CreateTitle(),
            description = _fixture.Create<string>(),
            showName,
            madeAsFilm = false
        });

        // Act
        var (categorised, options) = await ResolveFromPrefetched(url, prefetched);
        var classified = SubmitContentClassifier.Classify(options.ClassificationSignals!);
        var sut = _mocker.CreateInstance<CatalogueKindSubmitter>();
        var result = await sut.TrySubmit(categorised, options);

        // Assert
        options.ClassificationSignals!.MadeAsFilm.Should().BeFalse();
        options.ClassificationSignals.Series.Should().BeTrue();
        classified.ContentKind.Should().Be(SubmitClassification.TvShowEpisode);
        result.Should().NotBeNull();
        result!.EpisodeResult.Should().Be(SubmitResultState.Created);
        result.ContentKind.Should().Be(SubmitClassification.TvShowEpisode);
        _shows.Should().ContainSingle().Which.Name.Should().Be(showName);
        _episodes.Should().ContainSingle();
        _films.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "When Worker prefetchedMeta has no madeAsFilm key (a pre-fix cache entry) and no show name, the signals fall back " +
        "to the podcast-episode path, which is the regression the madeAsFilm field and stream-meta:v2 key prevent.")]
    public async Task prefetched_meta_without_made_as_film_falls_back_to_podcast_episode()
    {
        // Arrange
        UseEnabledFlag();
        var url = new Uri($"https://www.netflix.com/watch/{_fixture.CreateGuid():N}");
        var prefetched = WorkerPrefetchedMeta(new
        {
            title = _fixture.CreateTitle(),
            description = _fixture.Create<string>()
        });

        // Act
        var (categorised, options) = await ResolveFromPrefetched(url, prefetched);
        var classified = SubmitContentClassifier.Classify(options.ClassificationSignals!);
        var sut = _mocker.CreateInstance<CatalogueKindSubmitter>();
        var result = await sut.TrySubmit(categorised, options);

        // Assert
        classified.ContentKind.Should().Be(SubmitClassification.Episode);
        result.Should().BeNull();
        _films.Should().BeEmpty();
    }

    /// <summary>
    /// Deserialises the Worker's <c>prefetchedMeta</c> JSON the way the Isolated host binds submit bodies
    /// (<c>PropertyNameCaseInsensitive = true</c>).
    /// </summary>
    private static NonPodcastServiceItemMetaData WorkerPrefetchedMeta(object workerJson) =>
        JsonSerializer.Deserialize<NonPodcastServiceItemMetaData>(
            JsonSerializer.Serialize(workerJson),
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;

    /// <summary>
    /// The UrlSubmitter chain for a streaming URL with prefetched meta: handler (no scrape; the Netflix
    /// test adapter throws if extract is called) → CategorisedItem → classifier signals on SubmitOptions.
    /// </summary>
    private async Task<(CategorisedItem Categorised, SubmitOptions Options)> ResolveFromPrefetched(
        Uri url,
        NonPodcastServiceItemMetaData prefetched)
    {
        var handler = new StreamingServiceMetaDataHandler(
            NonPodcastSubmitAdapterResolverSupport.Create(),
            NullLogger<StreamingServiceMetaDataHandler>.Instance);
        var resolved = await handler.ResolveServiceItem(null, [], url, prefetched);
        var categorised = new CategorisedItem(null, null, null, null, null, null, resolved, Service.Other);
        var options = new SubmitOptions(
            null,
            MatchOtherServices: false,
            PersistToDatabase: true,
            PrefetchedMeta: prefetched,
            ClassificationSignals: SubmitContentClassifier.FromSubmission(url, categorised));
        return (categorised, options);
    }

    public static TheoryData<string, bool> KindsAndPlanOnly
    {
        get
        {
            var data = new TheoryData<string, bool>();
            foreach (var kind in new[] { "film", "tv", "news" })
            {
                data.Add(kind, false);
                data.Add(kind, true);
            }

            return data;
        }
    }

    private static CatalogueCreationKind CreationKind(string kind) => kind switch
    {
        "film" => CatalogueCreationKind.Film,
        "tv" => CatalogueCreationKind.TvShow,
        _ => CatalogueCreationKind.NewsOrganisation
    };

    private Mock<ICatalogueParentNameGuard> NameGuard(CatalogueParentNameCheck check)
    {
        var guard = _mocker.GetMock<ICatalogueParentNameGuard>();
        guard.Setup(x => x.Check(It.IsAny<CatalogueCreationKind>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(check);
        return guard;
    }

    private void NothingWasWritten()
    {
        _films.Should().BeEmpty();
        _shows.Should().BeEmpty();
        _episodes.Should().BeEmpty();
        _organisations.Should().BeEmpty();
        _reports.Should().BeEmpty();
    }

    [Theory(DisplayName =
        "When the name a film, TV show or news organisation submit would create is a live redirect source, the submit " +
        "is refused (Rejected, with a Blocked refusal naming the redirect key and target) and nothing is saved, " +
        "immediate or plan-only, because the new item's URLs would be redirected to another item (#1792).")]
    [MemberData(nameof(KindsAndPlanOnly))]
    public async Task create_is_refused_and_writes_nothing_when_the_name_is_a_live_redirect_source(
        string kind, bool planOnly)
    {
        // Arrange
        UseEnabledFlag();
        var name = _fixture.CreateTitle();
        var target = _fixture.CreateTitle();
        var guard = NameGuard(new CatalogueParentNameCheck(
            CatalogueParentNameOutcome.Blocked, "blocked by a rename", $"x/{name}", target));
        var source = NamedSource(kind, name);

        // Act
        var result = await _mocker.CreateInstance<CatalogueKindSubmitter>()
            .TrySubmit(Categorised(source), ImmediateOptions(kind, source.Url!) with { PlanOnly = planOnly });

        // Assert
        result.Should().NotBeNull();
        result!.Rejected.Should().BeTrue();
        result.RejectionMessage.Should().Be("blocked by a rename");
        result.NameRedirectRefusal.Should().NotBeNull();
        result.NameRedirectRefusal!.Outcome.Should().Be(CatalogueParentNameOutcome.Blocked);
        result.NameRedirectRefusal.IsRetryable.Should().BeFalse();
        result.NameRedirectRefusal.RedirectKey.Should().Be($"x/{name}");
        result.NameRedirectRefusal.RedirectTarget.Should().Be(target);
        result.Plan.Should().BeNull();
        result.PlayableId.Should().BeNull();
        guard.Verify(x => x.Check(CreationKind(kind), name, It.IsAny<CancellationToken>()), Times.Once);
        NothingWasWritten();
    }

    [Theory(DisplayName =
        "When the redirect store cannot be read, a film, TV show or news organisation create is refused as a retryable " +
        "Unavailable refusal and nothing is saved, as a rename fails and changes nothing when the same read fails (#1792).")]
    [MemberData(nameof(Kinds))]
    public async Task create_is_refused_as_retryable_when_the_redirect_store_cannot_be_read(string kind)
    {
        // Arrange
        UseEnabledFlag();
        NameGuard(new CatalogueParentNameCheck(CatalogueParentNameOutcome.Unavailable, "store unreadable, retry"));
        var source = NamedSource(kind, _fixture.CreateTitle());

        // Act
        var result = await _mocker.CreateInstance<CatalogueKindSubmitter>()
            .TrySubmit(Categorised(source), ImmediateOptions(kind, source.Url!));

        // Assert
        result!.Rejected.Should().BeTrue();
        result.NameRedirectRefusal!.Outcome.Should().Be(CatalogueParentNameOutcome.Unavailable);
        result.NameRedirectRefusal.IsRetryable.Should().BeTrue();
        NothingWasWritten();
    }

    [Theory(DisplayName =
        "When the name is not a live redirect source, a film, TV show or news organisation is created as before, and the " +
        "guard is asked once about the kind and the exact name being created (#1792).")]
    [MemberData(nameof(Kinds))]
    public async Task create_proceeds_when_the_name_is_clear(string kind)
    {
        // Arrange
        UseEnabledFlag();
        var name = _fixture.CreateTitle();
        var guard = NameGuard(new CatalogueParentNameCheck());
        var source = NamedSource(kind, name);

        // Act
        var result = await _mocker.CreateInstance<CatalogueKindSubmitter>()
            .TrySubmit(Categorised(source), ImmediateOptions(kind, source.Url!));

        // Assert
        result!.Rejected.Should().BeFalse();
        result.NameRedirectRefusal.Should().BeNull();
        result.EpisodeResult.Should().Be(SubmitResultState.Created);
        guard.Verify(x => x.Check(CreationKind(kind), name, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact(DisplayName =
        "A TV episode submitted under an existing show is stored without asking the redirect guard, even when the guard " +
        "would block the name, because only a show this submit creates is checked and an existing show never reads the store (#1792).")]
    public async Task tv_episode_under_an_existing_show_never_consults_the_guard()
    {
        // Arrange
        UseEnabledFlag();
        var series = _fixture.CreateTitle();
        _mocker.GetMock<ITvShowRepository>()
            .Setup(x => x.GetAllBy(It.IsAny<Expression<Func<TvShow, bool>>>()))
            .Returns(Yield([new TvShow(series)]));
        var guard = NameGuard(new CatalogueParentNameCheck(CatalogueParentNameOutcome.Blocked, "blocked"));
        var source = NamedSource("tv", series);

        // Act
        var result = await _mocker.CreateInstance<CatalogueKindSubmitter>()
            .TrySubmit(Categorised(source), TvOptions(source.Url!));

        // Assert
        result!.Rejected.Should().BeFalse();
        result.EpisodeResult.Should().Be(SubmitResultState.Created);
        _episodes.Should().ContainSingle();
        guard.Verify(
            x => x.Check(It.IsAny<CatalogueCreationKind>(), It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact(DisplayName =
        "A news report submitted under an existing organisation is stored without asking the redirect guard, even when " +
        "the guard would block the name, because an existing organisation never reads the redirect store (#1792).")]
    public async Task news_report_under_an_existing_organisation_never_consults_the_guard()
    {
        // Arrange
        UseEnabledFlag();
        var outlet = _fixture.CreateTitle();
        _mocker.GetMock<INewsOrganisationRepository>()
            .Setup(x => x.GetAllBy(It.IsAny<Expression<Func<NewsOrganisation, bool>>>()))
            .Returns(Yield([new NewsOrganisation(outlet)]));
        var guard = NameGuard(new CatalogueParentNameCheck(CatalogueParentNameOutcome.Blocked, "blocked"));
        var source = NamedSource("news", outlet);

        // Act
        var result = await _mocker.CreateInstance<CatalogueKindSubmitter>()
            .TrySubmit(Categorised(source), NewsOptions(source.Url!));

        // Assert
        result!.Rejected.Should().BeFalse();
        result.EpisodeResult.Should().Be(SubmitResultState.Created);
        _reports.Should().ContainSingle();
        guard.Verify(
            x => x.Check(It.IsAny<CatalogueCreationKind>(), It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact(DisplayName =
        "A film already stored for the submitted URL is enriched without asking the redirect guard, even when the guard " +
        "would block the title, because a resubmit of an existing film never reads the redirect store (#1792).")]
    public async Task resubmitting_an_existing_film_never_consults_the_guard()
    {
        // Arrange
        UseEnabledFlag();
        var source = NamedSource("film", _fixture.CreateTitle());
        var sut = _mocker.CreateInstance<CatalogueKindSubmitter>();
        await sut.TrySubmit(Categorised(source), FilmOptions(source.Url!));
        _films.Should().ContainSingle();
        var guard = NameGuard(new CatalogueParentNameCheck(CatalogueParentNameOutcome.Blocked, "blocked"));
        guard.Invocations.Clear(); // only calls after the first create count

        // Act
        var result = await sut.TrySubmit(Categorised(source), FilmOptions(source.Url!));

        // Assert
        result!.Rejected.Should().BeFalse();
        _films.Should().ContainSingle();
        guard.Verify(
            x => x.Check(It.IsAny<CatalogueCreationKind>(), It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Theory(DisplayName =
        "A film, TV show or news organisation whose name is a live redirect source is refused before the language gate is evaluated, so a curator is never prompted for a language and only then refused (#1792).")]
    [MemberData(nameof(Kinds))]
    public async Task blocked_name_never_reaches_the_language_gate(string kind)
    {
        // Arrange
        UseEnabledFlag();
        NameGuard(new CatalogueParentNameCheck(CatalogueParentNameOutcome.Blocked, "blocked"));
        var gate = _mocker.GetMock<ICatalogueLanguageGate>();
        var source = NamedSource(kind, _fixture.CreateTitle());

        // Act
        var result = await _mocker.CreateInstance<CatalogueKindSubmitter>()
            .TrySubmit(Categorised(source), ImmediateOptions(kind, source.Url!) with { EnforceLanguageGate = true });

        // Assert
        result!.NameRedirectRefusal.Should().NotBeNull();
        result.LanguageHold.Should().BeNull();
        gate.Invocations.Should().BeEmpty();
        NothingWasWritten();
    }

    [Theory(DisplayName =
        "When the redirect check is cancelled, the submit throws OperationCanceledException (the Api reports Failed) and " +
        "nothing is saved, because the guard runs before any write (#1792).")]
    [MemberData(nameof(Kinds))]
    public async Task cancelled_redirect_check_writes_nothing(string kind)
    {
        // Arrange
        // TrySubmit takes no CancellationToken, so the cancellation here comes from the (mocked) guard; the token-driven
        // path is pinned on the creator, which does take one.
        UseEnabledFlag();
        _mocker.GetMock<ICatalogueParentNameGuard>()
            .Setup(x => x.Check(It.IsAny<CatalogueCreationKind>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new OperationCanceledException());
        var source = NamedSource(kind, _fixture.CreateTitle());
        var sut = _mocker.CreateInstance<CatalogueKindSubmitter>();

        // Act
        var act = () => sut.TrySubmit(Categorised(source), ImmediateOptions(kind, source.Url!));

        // Assert
        await act.Should().ThrowAsync<OperationCanceledException>();
        NothingWasWritten();
    }

    [Theory(DisplayName =
        "With the default no-op guard (a host without the redirect store, such as the SubmitUrl and EnrichExistingEpisodes console apps) a film, TV " +
        "show or news organisation create is never blocked, so those hosts run unchanged (#1792).")]
    [MemberData(nameof(Kinds))]
    public async Task default_guard_never_blocks_a_create(string kind)
    {
        // Arrange
        UseEnabledFlag();
        _mocker.Use<ICatalogueParentNameGuard>(new NoOpCatalogueParentNameGuard());
        var source = NamedSource(kind, _fixture.CreateTitle());

        // Act
        var result = await _mocker.CreateInstance<CatalogueKindSubmitter>()
            .TrySubmit(Categorised(source), ImmediateOptions(kind, source.Url!));

        // Assert
        result!.Rejected.Should().BeFalse();
        result.NameRedirectRefusal.Should().BeNull();
        result.EpisodeResult.Should().Be(SubmitResultState.Created);
    }

    [Theory(DisplayName =
        "A submit that would create a film whose name an existing film already holds, ignoring case, is refused naming " +
        "that film and nothing is saved, immediate or plan-only, as film create, Move to film and Rename refuse it.")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task film_with_an_existing_name_is_not_created_again(bool planOnly)
    {
        // Arrange
        UseEnabledFlag();
        var name = _fixture.CreateTitle();
        var existing = new Film(name) { Id = _fixture.CreateGuid(), Description = _fixture.Create<string>() };
        _films.Add(existing);
        var guard = NameGuard(new CatalogueParentNameCheck());
        var url = TubiMovieUrl();
        var source = FilmSource(url, DifferentCasing(name));

        // Act
        var result = await _mocker.CreateInstance<CatalogueKindSubmitter>()
            .TrySubmit(Categorised(source), FilmOptions(url) with { PlanOnly = planOnly });

        // Assert
        result!.Rejected.Should().BeTrue();
        result.RejectionMessage.Should().Be("A film with this name already exists");
        result.FilmNameConflict.Should().Be(new FilmNameConflict(existing.Id, existing.Name));
        result.ContentKind.Should().Be(SubmitClassification.Film);
        result.Plan.Should().BeNull();
        result.PlayableId.Should().BeNull();
        _films.Should().ContainSingle().Which.Should().BeSameAs(existing);
        guard.Verify(
            x => x.Check(It.IsAny<CatalogueCreationKind>(), It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact(DisplayName =
        "A submit that would create a film with '/' in its name is refused, as film create and Move to film refuse it, " +
        "and nothing is saved.")]
    public async Task film_name_with_a_slash_is_refused()
    {
        // Arrange
        UseEnabledFlag();
        var url = TubiMovieUrl();
        var source = FilmSource(url, $"{_fixture.CreateTitle()}/{_fixture.CreateTitle()}");

        // Act
        var result = await _mocker.CreateInstance<CatalogueKindSubmitter>()
            .TrySubmit(Categorised(source), FilmOptions(url));

        // Assert
        result!.Rejected.Should().BeTrue();
        result.RejectionMessage.Should().Be("Film name cannot contain '/'");
        result.PlayableId.Should().BeNull();
        NothingWasWritten();
    }

    private void VerifyHeroPromoted(Guid playableId, bool expectPromoted) =>
        _mocker.GetMock<IHeroEpisodePromoter>().Verify(
            x => x.PromoteAsync(
                It.Is<IReadOnlyList<Guid>>(ids => ids.SequenceEqual(new[] { playableId })),
                It.IsAny<CancellationToken>()),
            expectPromoted ? Times.Once() : Times.Never());

    private void UseEnabledFlag() =>
        _mocker.Use(Options.Create(new SubmitContentTypesOptions { Enabled = true }));

    private SubmitOptions FilmOptions(Uri? url = null) =>
        new(
            null,
            MatchOtherServices: false,
            PersistToDatabase: true,
            ClassificationSignals: new SubmitClassificationSignals(
                url ?? new Uri($"https://www.netflix.com/watch/{_fixture.CreateGuid():N}"),
                MadeAsFilm: true));

    private SubmitOptions NewsOptions(Uri url) =>
        new(
            null,
            MatchOtherServices: false,
            PersistToDatabase: true,
            ClassificationSignals: new SubmitClassificationSignals(url, News: true));

    private SubmitOptions TvOptions(Uri? url = null) =>
        new(
            null,
            MatchOtherServices: false,
            PersistToDatabase: true,
            ClassificationSignals: new SubmitClassificationSignals(
                url ?? new Uri($"https://www.netflix.com/watch/{_fixture.CreateGuid():N}"),
                Series: true));

    private CategorisedItem Categorised(ResolvedNonPodcastServiceItem? source = null) =>
        new(null, null, null, null, null, null, source ?? Source(), Service.Other);

    private static CategorisedItem WithMatchingEpisode(Episode episode, ResolvedNonPodcastServiceItem source) =>
        new(null, null, episode, null, null, null, source, Service.Other);

    private ResolvedNonPodcastServiceItem Source(string? showName = null) =>
        new(
            StreamingService.Netflix,
            Url: new Uri($"https://www.netflix.com/watch/{_fixture.CreateGuid():N}"),
            Title: _fixture.CreateTitle(),
            Description: _fixture.Create<string>(),
            ShowName: showName);

    private ResolvedNonPodcastServiceItem FilmSource(Uri url, string? title = null) =>
        new(
            StreamingService.Tubi,
            Url: url,
            Title: title ?? _fixture.CreateTitle(),
            Description: _fixture.Create<string>(),
            MadeAsFilm: true);

    private ResolvedNonPodcastServiceItem SeriesSource(Uri url, string showName) =>
        FilmSource(url) with { ShowName = showName, MadeAsFilm = false };

    private ResolvedNonPodcastServiceItem OutletSource(Uri url, string outlet) =>
        FilmSource(url) with { Publisher = outlet, ShowName = outlet, MadeAsFilm = false };

    private (Uri First, Uri Second, Uri Canonical) TwoUrlsForSameFilm()
    {
        var id = _fixture.CreateAppleId();
        var first = new Uri($"https://www.tubitv.com/en-au/movies/{id}/{_fixture.CreateYouTubeId()}");
        var second = new Uri($"https://tubitv.com/en-gb/movies/{id}/{_fixture.CreateYouTubeId()}");
        var canonical = TubiUrlMatcher.CanonicalUrl(first);
        TubiUrlMatcher.CanonicalUrl(second).Should().Be(canonical);
        return (first, second, canonical);
    }

    private (Uri First, Uri Second, Uri Canonical) TwoUrlsForSameSeries()
    {
        var id = _fixture.CreateAppleId();
        var first = new Uri($"https://www.tubitv.com/en-au/tv-shows/{id}/{_fixture.CreateYouTubeId()}");
        var second = new Uri($"https://tubitv.com/en-gb/tv-shows/{id}/{_fixture.CreateYouTubeId()}");
        var canonical = TubiUrlMatcher.CanonicalUrl(first);
        TubiUrlMatcher.CanonicalUrl(second).Should().Be(canonical);
        return (first, second, canonical);
    }

    private Uri TubiMovieUrl()
    {
        var id = _fixture.CreateAppleId();
        return new Uri($"https://tubitv.com/movies/{id}");
    }

    private void UseStoredShows(params TvShow[] shows)
    {
        var stored = shows.ToList();
        _mocker.GetMock<ITvShowRepository>()
            .Setup(x => x.GetAllBy(It.IsAny<Expression<Func<TvShow, bool>>>()))
            .Returns((Expression<Func<TvShow, bool>> predicate) => Yield(stored.Where(predicate.Compile())));
    }

    private static string DifferentCasing(string value)
    {
        var upper = value.ToUpperInvariant();
        return string.Equals(upper, value, StringComparison.Ordinal)
            ? value.ToLowerInvariant()
            : upper;
    }

    private static string MixCasing(string lower)
    {
        var mixed = new string(lower.Select((character, index) =>
            index % 2 == 0 ? char.ToUpperInvariant(character) : character).ToArray());
        return mixed;
    }

    private static async IAsyncEnumerable<T> Empty<T>()
    {
        await Task.CompletedTask;
        yield break;
    }

    private static async IAsyncEnumerable<T> Yield<T>(IEnumerable<T> items)
    {
        foreach (var item in items)
        {
            yield return item;
        }

        await Task.CompletedTask;
    }

    // --- Plan and commit (#1211 S4 / #1681): flag-off regression and plan-only ---

    [Theory(DisplayName =
        "With today's options (plan-only off), a film, TV episode or news report submit still writes the new parent " +
        "before its item and returns no plan, because splitting submit into plan and commit must not change writes.")]
    [MemberData(nameof(Kinds))]
    public async Task immediate_submit_writes_parent_then_item_and_returns_no_plan(string kind)
    {
        // Arrange
        var order = RecordWriteOrder();
        var source = KindSource(_fixture.Create<string>());

        // Act
        var (result, parent, saved) = await SubmitKind(kind, source);

        // Assert
        result.Plan.Should().BeNull();
        var savedId = ((CosmosSelector)saved).Id;
        order.Should().Equal(parent is null ? [savedId] : [parent.Id, savedId]);
    }

    [Theory(DisplayName =
        "With plan-only on, a film, TV episode or news report submit writes nothing, claims no file key and " +
        "promotes no hero, and returns the writes a commit would make in order, so a staged submit can preview them.")]
    [MemberData(nameof(Kinds))]
    public async Task plan_only_writes_nothing_and_returns_the_plan(string kind)
    {
        // Arrange
        var allocator = new AutoMocker().GetMock<IFileKeyAllocator>();
        _mocker.Use(allocator.Object);
        var source = KindSource(_fixture.Create<string>());
        UseEnabledFlag();
        var sut = _mocker.CreateInstance<CatalogueKindSubmitter>();

        // Act
        var result = await sut.TrySubmit(Categorised(source), PlanOnly(kind, source.Url!));

        // Assert
        _films.Should().BeEmpty();
        _shows.Should().BeEmpty();
        _episodes.Should().BeEmpty();
        _organisations.Should().BeEmpty();
        _reports.Should().BeEmpty();
        allocator.VerifyNoOtherCalls();
        _mocker.GetMock<IHeroEpisodePromoter>().VerifyNoOtherCalls();
        result!.EpisodeResult.Should().Be(SubmitResultState.Created);
        var writes = result.Plan!.Writes;
        switch (kind)
        {
            case "film":
                writes.Should().ContainSingle().Which.Should().BeOfType<SubmitPlanCreatePublisher>()
                    .Which.FileKeyKind.Should().Be(FileKeyKind.Film);
                break;
            case "tv":
                var show = writes[0].Should().BeOfType<SubmitPlanCreatePublisher>().Subject;
                show.FileKeyKind.Should().Be(FileKeyKind.TvShow);
                writes[1].Should().BeOfType<SubmitPlanSavePlayable>()
                    .Which.Playable.Should().BeOfType<TvShowEpisode>()
                    .Which.TvShowId.Should().Be(show.Publisher.Id);
                writes.Should().HaveCount(2);
                break;
            default:
                var organisation = writes[0].Should().BeOfType<SubmitPlanCreatePublisher>().Subject;
                organisation.FileKeyKind.Should().Be(FileKeyKind.NewsOrganisation);
                writes[1].Should().BeOfType<SubmitPlanSavePlayable>()
                    .Which.Playable.Should().BeOfType<NewsReport>()
                    .Which.NewsOrganisationId.Should().Be(organisation.Publisher.Id);
                writes.Should().HaveCount(2);
                break;
        }
    }

    [Theory(DisplayName =
        "Committing a plan-only submit's plan writes the parent then the item, and committing it again upserts " +
        "the same ids without a new key, so a retry cannot duplicate.")]
    [MemberData(nameof(Kinds))]
    public async Task committing_the_plan_matches_the_immediate_writes(string kind)
    {
        // Arrange
        var order = RecordWriteOrder();
        var source = KindSource(_fixture.Create<string>());
        UseEnabledFlag();
        var sut = _mocker.CreateInstance<CatalogueKindSubmitter>();
        var planned = await sut.TrySubmit(Categorised(source), PlanOnly(kind, source.Url!));
        var committer = _mocker.CreateInstance<SubmitPlanCommitter>();
        var ids = planned!.Plan!.Writes.Select(PlannedId).ToArray();

        // Act
        await committer.Commit(planned.Plan);
        var keyAfterFirst = ParentKey(kind);
        await committer.Commit(planned.Plan);

        // Assert
        order.Should().Equal([.. ids, .. ids]);
        ParentKey(kind).Should().Be(keyAfterFirst);
        var parentId = ids[0];
        var expectedPrefix = kind switch
        {
            "film" => FileKeyFactory.FilmPrefix,
            "tv" => FileKeyFactory.PrefixFor(FileKeyKind.TvShow),
            _ => FileKeyFactory.PrefixFor(FileKeyKind.NewsOrganisation)
        };
        keyAfterFirst.Should().StartWith(expectedPrefix);
        ParentIdOf(kind).Should().Be(parentId);
    }

    [Fact(DisplayName =
        "With plan-only on, resubmitting a stored film's URL does not update the stored film and returns no plan, " +
        "because enriching an existing item is an ETag-guarded update that a staged submit only previews.")]
    public async Task plan_only_enrich_of_existing_film_writes_nothing()
    {
        // Arrange
        var url = TubiMovieUrl();
        UseEnabledFlag();
        var sut = _mocker.CreateInstance<CatalogueKindSubmitter>();
        await sut.TrySubmit(Categorised(FilmSource(url)), FilmOptions(url));
        var stored = _films.Should().ContainSingle().Subject;
        var source = FilmSource(url, stored.Name) with { Description = _fixture.Create<string>() };

        // Act
        var result = await sut.TrySubmit(Categorised(source), FilmOptions(url) with { PlanOnly = true });

        // Assert
        result!.Plan.Should().BeNull();
        _films.Should().ContainSingle();
        _mocker.GetMock<IFilmRepository>()
            .Verify(x => x.Update(It.IsAny<Guid>(), It.IsAny<Func<Film, bool>>()), Times.Never);
    }

    private SubmitOptions PlanOnly(string kind, Uri url) => kind switch
    {
        "film" => FilmOptions(url),
        "tv" => TvOptions(url),
        _ => NewsOptions(url)
    } with { PlanOnly = true };

    private static Guid PlannedId(SubmitPlanWrite write) => write switch
    {
        SubmitPlanCreatePublisher create => create.Publisher.Id,
        SubmitPlanSavePlayable save => save.Playable.Id,
        _ => throw new InvalidOperationException()
    };

    private string ParentKey(string kind) => kind switch
    {
        "film" => _films.Last().FileKey,
        "tv" => _shows.Last().FileKey,
        _ => _organisations.Last().FileKey
    };

    private Guid ParentIdOf(string kind) => kind switch
    {
        "film" => _films.Last().Id,
        "tv" => _shows.Last().Id,
        _ => _organisations.Last().Id
    };

    [Theory(DisplayName =
        "A new film, TV show or news organisation whose name is Latin is stored under the prefixed name-slug key, " +
        "and committing a plan-only submit of that name on its own instance yields the same key the immediate path " +
        "stores on its own instance, because allocation moved to commit but still uses the name captured at plan time.")]
    [MemberData(nameof(Kinds))]
    public async Task latin_name_key_matches_immediate_path_on_its_own_instance(string kind)
    {
        // Arrange
        var name = LatinName();
        var expected = PrefixedNameSlug(kind, name);
        var immediate = new CatalogueKindSubmitRules();
        var planned = new CatalogueKindSubmitRules();

        // Act
        var immediateKey = await immediate.SubmitImmediateParentKey(kind, name);
        var plannedKey = await planned.SubmitPlanThenCommitParentKey(kind, name);

        // Assert
        immediateKey.Should().Be(expected);
        plannedKey.Should().Be(immediateKey);
    }

    [Theory(DisplayName =
        "When a stored item already holds the Latin name-slug key, a new film, TV show or news organisation gets " +
        "the _2 suffix, and committing a plan-only submit on its own instance (with the same key already taken) " +
        "gets that same _2 key, because uniqueness is still decided by the allocator at commit.")]
    [MemberData(nameof(Kinds))]
    public async Task taken_latin_name_key_gets_suffix_on_both_paths(string kind)
    {
        // Arrange
        var name = LatinName();
        var taken = PrefixedNameSlug(kind, name);
        var immediate = new CatalogueKindSubmitRules();
        immediate.SeedTakenKey(kind, taken);
        var planned = new CatalogueKindSubmitRules();
        planned.SeedTakenKey(kind, taken);

        // Act
        var immediateKey = await immediate.SubmitImmediateParentKey(kind, name);
        var plannedKey = await planned.SubmitPlanThenCommitParentKey(kind, name);

        // Assert
        immediateKey.Should().Be($"{taken}_2");
        plannedKey.Should().Be(immediateKey);
    }

    [Theory(DisplayName =
        "When enrichment throws for a new film, TV show or news organisation, the file-key allocator is never " +
        "called and nothing is saved, because the key is claimed only at commit, after enrichment.")]
    [MemberData(nameof(Kinds))]
    public async Task enrichment_throw_claims_nothing(string kind)
    {
        // Arrange
        var recording = WrapAllocator();
        var enrichment = new AutoMocker().GetMock<ICatalogueSubmitEnrichment>();
        var failure = new InvalidOperationException(_fixture.Create<string>());
        enrichment
            .Setup(x => x.Enrich(It.IsAny<Film>(), It.IsAny<CategorisedItem>()))
            .ThrowsAsync(failure);
        enrichment
            .Setup(x => x.Enrich(
                It.IsAny<Playable>(),
                It.IsAny<Publisher>(),
                It.IsAny<CatalogueIndexingSource?>(),
                It.IsAny<CategorisedItem>()))
            .ThrowsAsync(failure);
        _mocker.Use(enrichment.Object);
        UseEnabledFlag();
        var source = NamedSource(kind, LatinName());
        var sut = _mocker.CreateInstance<CatalogueKindSubmitter>();

        // Act
        var act = () => sut.TrySubmit(Categorised(source), ImmediateOptions(kind, source.Url!));

        // Assert
        (await act.Should().ThrowAsync<InvalidOperationException>()).Which.Should().BeSameAs(failure);
        recording.AllocateCalls.Should().Be(0);
        _films.Should().BeEmpty();
        _shows.Should().BeEmpty();
        _episodes.Should().BeEmpty();
        _organisations.Should().BeEmpty();
        _reports.Should().BeEmpty();
    }

    private async Task<string> SubmitImmediateParentKey(string kind, string name)
    {
        UseEnabledFlag();
        var source = NamedSource(kind, name);
        var sut = _mocker.CreateInstance<CatalogueKindSubmitter>();
        var result = await sut.TrySubmit(Categorised(source), ImmediateOptions(kind, source.Url!));
        result!.EpisodeResult.Should().Be(SubmitResultState.Created);
        return ParentKey(kind);
    }

    private async Task<string> SubmitPlanThenCommitParentKey(string kind, string name)
    {
        UseEnabledFlag();
        var source = NamedSource(kind, name);
        var sut = _mocker.CreateInstance<CatalogueKindSubmitter>();
        var planned = await sut.TrySubmit(Categorised(source), PlanOnly(kind, source.Url!));
        planned!.Plan.Should().NotBeNull();
        await _mocker.CreateInstance<SubmitPlanCommitter>().Commit(planned.Plan);
        return ParentKey(kind);
    }

    private ResolvedNonPodcastServiceItem NamedSource(string kind, string name)
    {
        var description = _fixture.Create<string>();
        return kind == "film"
            ? Source() with { Title = name, Description = description }
            : KindSource(description) with { ShowName = name };
    }

    private SubmitOptions ImmediateOptions(string kind, Uri url) => kind switch
    {
        "film" => FilmOptions(url),
        "tv" => TvOptions(url),
        _ => NewsOptions(url)
    };

    private static string PrefixedNameSlug(string kind, string name) =>
        FileKeyFactory.PrefixFor(ParentFileKeyKind(kind)) + FileKeyFactory.GetFileKey(name);

    private static FileKeyKind ParentFileKeyKind(string kind) => kind switch
    {
        "film" => FileKeyKind.Film,
        "tv" => FileKeyKind.TvShow,
        _ => FileKeyKind.NewsOrganisation
    };

    private string LatinName()
    {
        for (var attempt = 0; attempt < 20; attempt++)
        {
            var name = _fixture.CreateTitle();
            if (FileKeyFactory.IsUsableSlug(FileKeyFactory.GetFileKey(name)))
            {
                return name;
            }
        }

        throw new InvalidOperationException("Could not create a Latin name with a usable file-key slug.");
    }

    private void SeedTakenKey(string kind, string takenKey)
    {
        switch (kind)
        {
            case "film":
                _films.Add(new Film(_fixture.CreateTitle()) { FileKey = takenKey });
                break;
            case "tv":
                _shows.Add(new TvShow(_fixture.CreateTitle()) { FileKey = takenKey });
                break;
            default:
                _organisations.Add(new NewsOrganisation(_fixture.CreateTitle()) { FileKey = takenKey });
                break;
        }
    }

    private RecordingFileKeyAllocator WrapAllocator()
    {
        var recording = new RecordingFileKeyAllocator(_mocker.Get<IFileKeyAllocator>());
        _mocker.Use<IFileKeyAllocator>(recording);
        return recording;
    }

    private sealed class RecordingFileKeyAllocator(IFileKeyAllocator inner) : IFileKeyAllocator
    {
        public int AllocateCalls { get; private set; }

        public Task<string> Allocate(FileKeyKind kind, string name, Guid id, string? fallbackSlug = null)
        {
            AllocateCalls++;
            return inner.Allocate(kind, name, id, fallbackSlug);
        }

        public Task<string> AllocateForRename(FileKeyKind kind, string name, Guid id, string? currentKey) =>
            inner.AllocateForRename(kind, name, id, currentKey);

        public Task<string> RepairIfUnusable(FileKeyKind kind, string name, Guid id, string? currentKey) =>
            inner.RepairIfUnusable(kind, name, id, currentKey);

        public Task Release(string fileKey, Guid ownerId) => inner.Release(fileKey, ownerId);

        public ValueTask DisposeAsync() => inner.DisposeAsync();
    }

    /// <summary>Records every catalogue Save, across containers, in call order (still stored in the lists).</summary>
    private List<Guid> RecordWriteOrder()
    {
        var order = new List<Guid>();
        _mocker.GetMock<IFilmRepository>().Setup(x => x.Save(It.IsAny<Film>()))
            .Callback<Film>(film => { order.Add(film.Id); _films.Add(film); }).Returns(Task.CompletedTask);
        _mocker.GetMock<ITvShowRepository>().Setup(x => x.Save(It.IsAny<TvShow>()))
            .Callback<TvShow>(show => { order.Add(show.Id); _shows.Add(show); }).Returns(Task.CompletedTask);
        _mocker.GetMock<ITvShowEpisodeRepository>().Setup(x => x.Save(It.IsAny<TvShowEpisode>()))
            .Callback<TvShowEpisode>(episode => { order.Add(episode.Id); _episodes.Add(episode); })
            .Returns(Task.CompletedTask);
        _mocker.GetMock<INewsOrganisationRepository>().Setup(x => x.Save(It.IsAny<NewsOrganisation>()))
            .Callback<NewsOrganisation>(organisation => { order.Add(organisation.Id); _organisations.Add(organisation); })
            .Returns(Task.CompletedTask);
        _mocker.GetMock<INewsReportRepository>().Setup(x => x.Save(It.IsAny<NewsReport>()))
            .Callback<NewsReport>(report => { order.Add(report.Id); _reports.Add(report); })
            .Returns(Task.CompletedTask);
        return order;
    }
}
