using System.Linq.Expressions;
using AutoFixture;
using FluentAssertions;
using Microsoft.Extensions.Options;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Catalogue.Authority;
using RedditPodcastPoster.Episodes.TestSupport.Fakes;
using RedditPodcastPoster.Models.Films;
using RedditPodcastPoster.Models.Services;
using RedditPodcastPoster.PodcastServices.Abstractions.Categorisers;
using RedditPodcastPoster.PodcastServices.Abstractions.Exceptions;
using RedditPodcastPoster.PodcastServices.Abstractions.Streaming;
using RedditPodcastPoster.UrlSubmission.Tests.Support;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Models.ContentKinds;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.News;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.Models.StagedSubmissions;
using RedditPodcastPoster.Models.TvShows;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.PodcastServices.Abstractions.Models;
using RedditPodcastPoster.UrlSubmission.Categorisation;
using RedditPodcastPoster.UrlSubmission.Exceptions;
using RedditPodcastPoster.UrlSubmission.Languages;
using RedditPodcastPoster.UrlSubmission.Models;
using RedditPodcastPoster.UrlSubmission.Planning;
using RedditPodcastPoster.UrlSubmission.Services;
using RedditPodcastPoster.UrlSubmission.Staging;
using RedditPodcastPoster.UrlSubmission.Submitters;
using Xunit;
using Service = RedditPodcastPoster.Models.Podcasts.Service;

namespace RedditPodcastPoster.UrlSubmission.Tests.BusinessRules.UrlSubmission;

/// <summary>Promoting a signed-out queue URL to a staged submission (#2019, Api#353).</summary>
public class StagedSubmissionPromoteRules
{
    private static readonly Uri Url = new("https://open.spotify.com/episode/4abcXYZ?si=share");

    private readonly AutoMocker _mocker = new();
    private readonly Fixture _fixture = new();
    private readonly List<SubmitOptions> _submitCalls = [];
    private readonly List<StagedSubmission> _saved = [];
    private SubmitResult _planned = new(SubmitResultState.None, SubmitResultState.None);
    private Episode? _matchingEpisode;

    public StagedSubmissionPromoteRules()
    {
        _mocker.GetMock<IUrlCategoriser>()
            .Setup(x => x.Categorise(
                It.IsAny<Podcast?>(),
                It.IsAny<Uri>(),
                It.IsAny<IndexingContext>(),
                It.IsAny<bool>(),
                It.IsAny<NonPodcastServiceItemMetaData?>(),
                It.IsAny<bool>()))
            .ReturnsAsync(() => new CategorisedItem(null, null, _matchingEpisode, null, null, null, null, Service.Other));
        _mocker.GetMock<IEpisodeUrlRouter>()
            .Setup(x => x.RouteByOwner(It.IsAny<Uri>(), It.IsAny<IndexingContext>()))
            .ReturnsAsync(new EpisodeUrlRoute(null, null, null));
        _mocker.GetMock<IStagedSubmissionClaimStore>()
            .Setup(x => x.TryClaim(It.IsAny<IReadOnlyCollection<string>>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        _mocker.GetMock<IStagedSubmissionRepository>()
            .Setup(x => x.Save(It.IsAny<StagedSubmission>()))
            .Callback<StagedSubmission>(_saved.Add)
            .Returns(Task.CompletedTask);
        _mocker.GetMock<IStagedSubmissionRepository>()
            .Setup(x => x.GetActiveByNormalisedUrl(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(AsyncItems<StagedSubmission>());
        _mocker.GetMock<IPodcastRepository>()
            .Setup(x => x.GetAllBy(It.IsAny<Expression<Func<Podcast, bool>>>()))
            .Returns(AsyncItems<Podcast>());
        _mocker.GetMock<ITvShowRepository>()
            .Setup(x => x.GetAllBy(It.IsAny<Expression<Func<TvShow, bool>>>()))
            .Returns(AsyncItems<TvShow>());
        _mocker.GetMock<INewsOrganisationRepository>()
            .Setup(x => x.GetAllBy(It.IsAny<Expression<Func<NewsOrganisation, bool>>>()))
            .Returns(AsyncItems<NewsOrganisation>());
        _mocker.GetMock<IUrlSubmitter>()
            .Setup(x => x.Submit(It.IsAny<Uri>(), It.IsAny<IndexingContext>(), It.IsAny<SubmitOptions>()))
            .Callback<Uri, IndexingContext, SubmitOptions>((_, _, options) => _submitCalls.Add(options))
            .ReturnsAsync(() => _planned);
    }

    [Fact(DisplayName =
        "when a new link is promoted, one staged item is saved with source SignedOutQueue under the curator, because the pending list must show where it came from")]
    public async Task promoted_new_link_is_staged_from_the_signed_out_queue()
    {
        // Arrange
        _planned = NewItem();
        var submitter = Submitter();

        // Act
        var outcome = await Promote(submitter);

        // Assert
        outcome.Kind.Should().Be(StageOutcomeKind.Staged);
        var document = _saved.Should().ContainSingle().Subject;
        outcome.StagedSubmissionId.Should().Be(document.Id);
        document.Source.Should().Be(StagedSubmissionSource.SignedOutQueue);
        document.Submitter.Subject.Should().Be(submitter.Subject);
        _submitCalls.Should().ContainSingle().Which.PlanOnly.Should().BeTrue();
    }

    private Task<PromotePreview> Preview(Uri url) =>
        Sut().PreviewPromoted(url, Submitter(), new IndexingContext(), new SubmitOptions(null, true));

    [Fact(DisplayName =
        "when a new link is previewed, then it is reported as a new item and nothing is claimed or saved, because a preview only looks")]
    public async Task preview_of_a_new_link_writes_nothing()
    {
        // Arrange
        _planned = NewItem();

        // Act
        var preview = await Preview(Url);

        // Assert
        preview.Outcome.Should().Be(PromotePreviewOutcome.NewItem);
        preview.Readable.Should().BeTrue();
        preview.Title.Should().NotBeNullOrWhiteSpace();
        _saved.Should().BeEmpty();
        _submitCalls.Should().OnlyContain(x => x.PlanOnly);
        _mocker.GetMock<IStagedSubmissionClaimStore>().VerifyNoOtherCalls();
    }

    [Fact(DisplayName =
        "when a link is previewed, then lookups are told to save nothing and the plan is marked a preview, so nothing is healed or claimed")]
    public async Task preview_asks_for_a_look_only_lookup_and_plan()
    {
        // Arrange
        _planned = NewItem();

        // Act
        await Preview(Url);

        // Assert
        _mocker.GetMock<IEpisodeUrlRouter>()
            .Verify(x => x.RouteByOwner(Url, It.Is<IndexingContext>(c => c.SaveNothing)), Times.Once);
        _submitCalls.Should().OnlyContain(x => x.Preview && x.PlanOnly);
    }

    [Fact(DisplayName =
        "when a previewed link is stored and a submit would enrich it, then the preview names the stored item and says a direct submit would add the link")]
    public async Task preview_of_a_stored_link_names_the_item()
    {
        // Arrange
        var episode = _fixture.Create<Episode>();
        _matchingEpisode = episode;
        _planned = new SubmitResult(SubmitResultState.Enriched, SubmitResultState.None, Episode: episode);

        // Act
        var preview = await Preview(Url);

        // Assert
        preview.Outcome.Should().Be(PromotePreviewOutcome.AlreadyInCatalogue);
        preview.Existing!.Id.Should().Be(episode.Id);
        preview.Title.Should().Be(episode.Title);
        preview.SubmitWouldAddLink.Should().BeTrue();
        _saved.Should().BeEmpty();
        _submitCalls.Should().OnlyContain(x => x.PlanOnly);
    }

    [Fact(DisplayName = "when a previewed link cannot be looked at, then the preview says it cannot be read instead of failing")]
    public async Task preview_of_an_unreadable_link_says_so()
    {
        // Arrange
        GivenRoutingThrows(new InvalidOperationException(_fixture.Create<string>()));

        // Act
        var preview = await Preview(Url);

        // Assert
        preview.Outcome.Should().Be(PromotePreviewOutcome.Unknown);
        preview.Readable.Should().BeFalse();
        preview.Message.Should().NotBeNullOrWhiteSpace();
        preview.Failure.Should().NotBeNull();
        _saved.Should().BeEmpty();
    }

    [Theory(DisplayName =
        "when a promoted link is already in the catalogue, even one a submit would enrich, then nothing is staged and only the plan-only submit runs, because a promote never changes the catalogue")]
    [InlineData(SubmitResultState.Enriched, SubmitResultState.None, true)]
    [InlineData(SubmitResultState.Enriched, SubmitResultState.Enriched, true)]
    [InlineData(SubmitResultState.EpisodeAlreadyExists, SubmitResultState.Enriched, true)]
    [InlineData(SubmitResultState.EpisodeAlreadyExists, SubmitResultState.None, false)]
    [InlineData(SubmitResultState.None, SubmitResultState.PodcastRemoved, false)]
    public async Task promoted_link_already_in_catalogue_writes_nothing(
        SubmitResultState episode, SubmitResultState podcast, bool hasPlan)
    {
        // Arrange
        _planned = new SubmitResult(episode, podcast,
            Plan: hasPlan ? SubmitPlan.Of(new SubmitPlanSaveEpisode(_fixture.Create<Episode>())) : null);

        // Act
        var outcome = await Promote(Submitter());

        // Assert
        outcome.Kind.Should().Be(StageOutcomeKind.AlreadyInCatalogue);
        _saved.Should().BeEmpty();
        _submitCalls.Should().OnlyContain(x => x.PlanOnly);
    }

    [Fact(DisplayName =
        "when the categoriser matches a stored episode, then the link is already in the catalogue even if a language hold would otherwise stage it")]
    public async Task promoted_link_matching_a_stored_episode_is_not_staged_on_a_hold()
    {
        // Arrange
        _matchingEpisode = _fixture.Create<Episode>();
        _planned = LanguageHeld();

        // Act
        var outcome = await Promote(Submitter());

        // Assert
        outcome.Kind.Should().Be(StageOutcomeKind.AlreadyInCatalogue);
        _saved.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "when a film stores the promoted streaming link and submit content types are off, then the link is already in the catalogue and no submit runs")]
    public async Task promoted_streaming_link_held_by_a_film_is_already_in_catalogue()
    {
        // Arrange
        var url = IplayerUrl();
        var film = new Film(_fixture.Create<string>()) { Services = Links(url) };
        var lookup = RealLookup(new InMemoryEpisodeRepository());
        lookup.GetMock<IFilmRepository>()
            .Setup(x => x.GetBy(It.IsAny<Expression<Func<Film, bool>>>()))
            .ReturnsAsync((Expression<Func<Film, bool>> predicate) => predicate.Compile()(film) ? film : null);

        // Act
        var outcome = await Sut().StagePromoted(url, Submitter(), new IndexingContext(), new SubmitOptions(null, true));

        // Assert
        outcome.Kind.Should().Be(StageOutcomeKind.AlreadyInCatalogue);
        _saved.Should().BeEmpty();
        _submitCalls.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "when a podcast episode stores the promoted streaming link, then the link is already in the catalogue, because a streaming link has no channel owner to find it by")]
    public async Task promoted_streaming_link_held_by_a_podcast_episode_is_already_in_catalogue()
    {
        // Arrange
        var url = IplayerUrl();
        var episodes = new InMemoryEpisodeRepository();
        var episode = _fixture.Create<Episode>();
        episode.Services = Links(url);
        episodes.Seed(episode);
        RealLookup(episodes);

        // Act
        var outcome = await Sut().StagePromoted(url, Submitter(), new IndexingContext(), new SubmitOptions(null, true));

        // Assert
        outcome.Kind.Should().Be(StageOutcomeKind.AlreadyInCatalogue);
        _saved.Should().BeEmpty();
        _submitCalls.Should().BeEmpty();
    }

    [Fact(DisplayName = "when nothing stores the promoted streaming link, then it is staged")]
    public async Task promoted_unstored_streaming_link_is_staged()
    {
        // Arrange
        RealLookup(new InMemoryEpisodeRepository());
        _planned = NewItem();

        // Act
        var outcome = await Sut()
            .StagePromoted(IplayerUrl(), Submitter(), new IndexingContext(), new SubmitOptions(null, true));

        // Assert
        outcome.Kind.Should().Be(StageOutcomeKind.Staged);
        _saved.Should().ContainSingle();
    }

    [Fact(DisplayName =
        "when a language hold hides that the link matches a stored item on another platform, then it is already in the catalogue and not staged")]
    public async Task promoted_held_link_matching_a_stored_item_is_already_in_catalogue()
    {
        // Arrange
        var held = LanguageHeld();
        var matched = new SubmitResult(SubmitResultState.EpisodeAlreadyExists, SubmitResultState.None);
        _mocker.GetMock<IUrlSubmitter>()
            .Setup(x => x.Submit(It.IsAny<Uri>(), It.IsAny<IndexingContext>(), It.IsAny<SubmitOptions>()))
            .Callback<Uri, IndexingContext, SubmitOptions>((_, _, options) => _submitCalls.Add(options))
            .ReturnsAsync((Uri _, IndexingContext _, SubmitOptions options) =>
                options.EnforceLanguageGate ? held : matched);

        // Act
        var outcome = await Sut().StagePromoted(Url, Submitter(), new IndexingContext(),
            new SubmitOptions(null, true, EnforceLanguageGate: true));

        // Assert
        outcome.Kind.Should().Be(StageOutcomeKind.AlreadyInCatalogue);
        _saved.Should().BeEmpty();
        _submitCalls.Should().OnlyContain(x => x.PlanOnly);
    }

    [Fact(DisplayName =
        "when a promoted link can never be resolved, then it is rejected with a readable reason and nothing is " +
        "staged, because retrying cannot help")]
    public async Task promoted_unresolvable_link_is_rejected()
    {
        // Arrange
        var message = _fixture.Create<string>();
        GivenRoutingThrows(new UnsupportedLinkException(_fixture.Create<string>(), message));

        // Act
        var outcome = await Promote(Submitter());

        // Assert
        outcome.Kind.Should().Be(StageOutcomeKind.Rejected);
        outcome.RejectionMessage.Should().Be(message);
        _saved.Should().BeEmpty();
    }

    [Fact(DisplayName = "when Spotify has no episode for a promoted link, then it is rejected rather than failing")]
    public async Task promoted_missing_spotify_episode_is_rejected()
    {
        // Arrange
        GivenRoutingThrows(new EpisodeNotFoundException(_fixture.Create<string>(), Service.Spotify));

        // Act
        var outcome = await Promote(Submitter());

        // Assert
        outcome.Kind.Should().Be(StageOutcomeKind.Rejected);
        outcome.RejectionMessage.Should().Contain("Spotify");
    }

    [Fact(DisplayName =
        "when the owner of a promoted link could not be checked, then the failure is not turned into a rejection, " +
        "because the link may be fine on a retry")]
    public async Task promoted_link_with_a_transient_failure_stays_retryable()
    {
        // Arrange
        GivenRoutingThrows(new InvalidOperationException(_fixture.Create<string>()));

        // Act
        var act = () => Promote(Submitter());

        // Assert
        await act.Should().ThrowAsync<InvalidOperationException>();
        _saved.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "when a promoted link from another service hits a missing Spotify episode on the way, then it is not reported " +
        "as that link being gone from Spotify, because the link is not a Spotify link")]
    public async Task missing_spotify_episode_for_another_services_link_is_not_blamed_on_the_link()
    {
        // Arrange
        GivenRoutingThrows(new EpisodeNotFoundException(_fixture.Create<string>(), Service.Spotify));

        // Act
        var act = () => Sut().StagePromoted(IplayerUrl(), Submitter(), new IndexingContext(), new SubmitOptions(null, true));

        // Assert
        await act.Should().ThrowAsync<EpisodeNotFoundException>();
    }

    private void GivenRoutingThrows(Exception exception) =>
        _mocker.GetMock<IEpisodeUrlRouter>()
            .Setup(x => x.RouteByOwner(It.IsAny<Uri>(), It.IsAny<IndexingContext>()))
            .ThrowsAsync(exception);

    private Uri IplayerUrl() => new($"https://www.bbc.co.uk/iplayer/episode/{_fixture.Create<Guid>():N}");

    private static Dictionary<string, ServiceLink> Links(Uri url) => new(StringComparer.Ordinal)
    {
        [StreamingServiceWire.ToKey(StreamingService.BbcIplayer)] = new() { Url = url }
    };

    /// <summary>The real stored-URL lookup over fake repositories, with submit content types at their default (off).</summary>
    private AutoMocker RealLookup(IEpisodeRepository episodes)
    {
        var lookup = new AutoMocker();
        lookup.Use(Options.Create(new SubmitContentTypesOptions()));
        lookup.Use(episodes);
        lookup.Use<INonPodcastServiceAdapterResolver>(NonPodcastSubmitAdapterResolverSupport.Create());
        _mocker.Use<IUrlMembershipLookup>(lookup.CreateInstance<UrlMembershipLookup>());
        return lookup;
    }

    [Fact(DisplayName =
        "when a promoted link needs a language answer, then it is staged with the hold, as a website submit is")]
    public async Task promoted_link_with_a_hold_is_staged()
    {
        // Arrange
        _planned = LanguageHeld();

        // Act
        var outcome = await Promote(Submitter());

        // Assert
        outcome.Kind.Should().Be(StageOutcomeKind.Staged);
        _saved.Should().ContainSingle().Which.Scraped.Language!.Hold.Should().NotBeNull();
    }

    [Fact(DisplayName =
        "when the plan-only submit finds nothing to add and nothing stored, then the promote is rejected, because claiming it is in the catalogue would lose the link")]
    public async Task promoted_link_with_no_result_is_rejected()
    {
        // Arrange
        _planned = new SubmitResult(SubmitResultState.None, SubmitResultState.None);

        // Act
        var outcome = await Promote(Submitter());

        // Assert
        outcome.Kind.Should().Be(StageOutcomeKind.Rejected);
        outcome.RejectionMessage.Should().NotBeNullOrWhiteSpace();
        _saved.Should().BeEmpty();
        _submitCalls.Should().OnlyContain(x => x.PlanOnly);
    }

    [Fact(DisplayName = "when the submit refuses a promoted link, then it is rejected with that message and nothing is staged")]
    public async Task promoted_link_refused_by_the_submit_is_rejected()
    {
        // Arrange
        var message = _fixture.Create<string>();
        _planned = new SubmitResult(SubmitResultState.None, SubmitResultState.None,
            Rejected: true, RejectionMessage: message);

        // Act
        var outcome = await Promote(Submitter());

        // Assert
        outcome.Kind.Should().Be(StageOutcomeKind.Rejected);
        outcome.RejectionMessage.Should().Be(message);
        _saved.Should().BeEmpty();
    }

    [Fact(DisplayName = "when a BBC News page is promoted, then it is rejected and nothing is looked up or staged")]
    public async Task promoted_bbc_news_page_is_rejected()
    {
        // Arrange
        var sut = Sut();

        // Act
        var outcome = await sut.StagePromoted(new Uri($"https://www.bbc.co.uk/news/articles/{_fixture.Create<string>()}"),
            Submitter(), new IndexingContext(), new SubmitOptions(null, true));

        // Assert
        outcome.Kind.Should().Be(StageOutcomeKind.Rejected);
        outcome.RejectionMessage.Should().Be(BbcNewsSubmitRejection.Message);
        _submitCalls.Should().BeEmpty();
        _saved.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "when an active staged item already holds the link, then promoting it returns that item and saves nothing, so repeating is safe")]
    public async Task promoted_link_already_staged_returns_the_item()
    {
        // Arrange
        var held = new StagedSubmission
        {
            Id = _fixture.Create<Guid>(),
            State = StagedSubmissionState.Staged,
            SubmittedUrl = Url,
            NormalisedUrls = [StagedSubmissionUrlNormaliser.Normalise(Url)],
            Submitter = Submitter()
        };
        _mocker.GetMock<IStagedSubmissionRepository>()
            .Setup(x => x.GetActiveByNormalisedUrl(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(AsyncItems(held));

        // Act
        var outcome = await Promote(Submitter());

        // Assert
        outcome.Kind.Should().Be(StageOutcomeKind.StagedByOther);
        outcome.StagedSubmissionId.Should().Be(held.Id);
        _saved.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "when another request holds the staging claim, then a promote answers busy rather than rejected, so the queue row is retried")]
    public async Task promoted_link_claimed_elsewhere_is_busy()
    {
        // Arrange
        _planned = NewItem();
        _mocker.GetMock<IStagedSubmissionClaimStore>()
            .Setup(x => x.TryClaim(It.IsAny<IReadOnlyCollection<string>>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);

        // Act
        var outcome = await Promote(Submitter());

        // Assert
        outcome.Kind.Should().Be(StageOutcomeKind.Busy);
        _saved.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "when submitStaging is off, then a promote is disabled and never runs the immediate submit")]
    public async Task promote_with_flag_off_does_nothing()
    {
        // Arrange
        var sut = Sut(enabled: false);

        // Act
        var outcome = await sut.StagePromoted(Url, Submitter(), new IndexingContext(), new SubmitOptions(null, true));

        // Assert
        outcome.Kind.Should().Be(StageOutcomeKind.Disabled);
        _submitCalls.Should().BeEmpty();
        _saved.Should().BeEmpty();
    }

    private Task<StageOutcome> Promote(StagedSubmissionSubmitter submitter) =>
        Sut().StagePromoted(Url, submitter, new IndexingContext(), new SubmitOptions(null, true));

    private StagedSubmissionService Sut(bool enabled = true)
    {
        _mocker.Use<IOptions<SubmitStagingOptions>>(Options.Create(new SubmitStagingOptions { Enabled = enabled }));
        return _mocker.CreateInstance<StagedSubmissionService>();
    }

    private SubmitResult NewItem() => new(
        SubmitResultState.Created,
        SubmitResultState.None,
        Plan: SubmitPlan.Of(new SubmitPlanSaveEpisode(_fixture.Create<Episode>())));

    private SubmitResult LanguageHeld() => new(
        SubmitResultState.None,
        SubmitResultState.None,
        LanguageHold: new CatalogueLanguageHold(_fixture.Create<string>(), _fixture.Create<string>(), []));

    private StagedSubmissionSubmitter Submitter() => new()
    {
        Subject = _fixture.Create<string>(),
        Permission = "curate"
    };

    private static async IAsyncEnumerable<T> AsyncItems<T>(params T[] items)
    {
        foreach (var item in items)
        {
            yield return item;
        }

        await Task.CompletedTask;
    }
}
