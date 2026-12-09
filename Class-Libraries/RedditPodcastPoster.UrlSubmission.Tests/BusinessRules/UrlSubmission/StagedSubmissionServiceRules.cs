using FluentAssertions;
using Microsoft.Extensions.Options;
using Moq;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.Models.StagedSubmissions;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.PodcastServices.Abstractions.Models;
using RedditPodcastPoster.UrlSubmission.Categorisation;
using RedditPodcastPoster.UrlSubmission.Languages;
using RedditPodcastPoster.UrlSubmission.Models;
using RedditPodcastPoster.UrlSubmission.Planning;
using RedditPodcastPoster.UrlSubmission.Services;
using RedditPodcastPoster.UrlSubmission.Staging;
using RedditPodcastPoster.UrlSubmission.Submitters;
using Xunit;

namespace RedditPodcastPoster.UrlSubmission.Tests.BusinessRules.UrlSubmission;

/// <summary>Stage, duplicates, get, list and discard of staged submissions (#1211 / S6).</summary>
public class StagedSubmissionServiceRules
{
    private const string EpisodeUrl = "https://open.spotify.com/episode/4abcXYZ?si=share";
    private static readonly Uri Url = new(EpisodeUrl);

    private readonly Mock<IStagedSubmissionRepository> _repository = new();
    private readonly Mock<IUrlSubmitter> _submitter = new();
    private readonly Mock<IUrlCategoriser> _categoriser = new();
    private readonly Mock<IEpisodeUrlRouter> _router = new();
    private readonly List<SubmitOptions> _submitCalls = [];

    public StagedSubmissionServiceRules()
    {
        _categoriser.Setup(x => x.Categorise(
                It.IsAny<Podcast?>(),
                It.IsAny<Uri>(),
                It.IsAny<IndexingContext>(),
                It.IsAny<bool>(),
                It.IsAny<NonPodcastServiceItemMetaData?>(),
                It.IsAny<bool>()))
            .ReturnsAsync(new CategorisedItem(null, null, null, null, null, null, null, Service.Other));
        _router.Setup(x => x.RouteByOwner(It.IsAny<Uri>(), It.IsAny<IndexingContext>()))
            .ReturnsAsync(new EpisodeUrlRoute(null, null, null));
        _repository.Setup(x => x.Save(It.IsAny<StagedSubmission>())).Returns(Task.CompletedTask);
        _repository.Setup(x => x.GetActiveByNormalisedUrl(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(AsyncItems());
        _submitter.Setup(x => x.Submit(It.IsAny<Uri>(), It.IsAny<IndexingContext>(), It.IsAny<SubmitOptions>()))
            .Callback<Uri, IndexingContext, SubmitOptions>((_, _, options) => _submitCalls.Add(options))
            .ReturnsAsync(new SubmitResult(SubmitResultState.Enriched, SubmitResultState.None));
    }

    [Fact(DisplayName =
        "submitStaging is off by default, so the stage path runs the immediate submit unchanged")]
    public void SubmitStagingIsOffByDefault()
    {
        // Arrange
        new SubmitStagingOptions().Enabled.Should().BeFalse();
        SubmitStagingOptions.SectionName.Should().Be("submitStaging");
    }

    [Fact(DisplayName =
        "with submitStaging off, stage runs the immediate submit with the caller's options and stages nothing")]
    public async Task FlagOffRunsImmediateSubmitAndStagesNothing()
    {
        // Arrange
        var sut = CreateSut(enabled: false);
        var options = new SubmitOptions(null, true);

        // Act
        var outcome = await sut.Stage(Url, Submitter("auth0|a"), new IndexingContext(), options);

        // Assert
        outcome.Kind.Should().Be(StageOutcomeKind.Immediate);
        _submitCalls.Should().ContainSingle().Which.Should().Be(options);
        _repository.Verify(x => x.Save(It.IsAny<StagedSubmission>()), Times.Never);
        _repository.Verify(x => x.GetActiveByNormalisedUrl(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact(DisplayName =
        "a staged submit writes only the staged document and never asks for a persisting submit, so no catalogue row is written")]
    public async Task StageWritesOnlyTheStagedDocument()
    {
        // Arrange
        _submitter.Setup(x => x.Submit(It.IsAny<Uri>(), It.IsAny<IndexingContext>(), It.IsAny<SubmitOptions>()))
            .Callback<Uri, IndexingContext, SubmitOptions>((_, _, options) => _submitCalls.Add(options))
            .ReturnsAsync(PlannedResult());
        var sut = CreateSut();

        // Act
        var outcome = await sut.Stage(Url, Submitter("auth0|a"), new IndexingContext(), new SubmitOptions(null, true));

        // Assert
        outcome.Kind.Should().Be(StageOutcomeKind.Staged);
        _submitCalls.Should().ContainSingle().Which.PlanOnly.Should().BeTrue();
        _repository.Verify(x => x.Save(It.IsAny<StagedSubmission>()), Times.Once);
        var saved = outcome.Submission!;
        saved.State.Should().Be(StagedSubmissionState.Staged);
        saved.Submitter.Subject.Should().Be("auth0|a");
        saved.NormalisedUrls.Should().ContainSingle()
            .Which.Should().Be("https://open.spotify.com/episode/4abcXYZ");
        saved.Scraped.Title.Should().Be("A planned episode");
        saved.Guess.Should().NotBeNull();
    }

    [Fact(DisplayName =
        "a language gate hold is stored on the staged document instead of being returned as a decision")]
    public async Task LanguageHoldIsStoredOnTheDocument()
    {
        // Arrange
        _submitter.Setup(x => x.Submit(It.IsAny<Uri>(), It.IsAny<IndexingContext>(), It.IsAny<SubmitOptions>()))
            .ReturnsAsync(new SubmitResult(
                SubmitResultState.None,
                SubmitResultState.None,
                LanguageHold: new CatalogueLanguageHold(
                    "fr",
                    "French",
                    [new CatalogueLanguageSignal("title", "Title", "Bonjour", "non-english")])));
        var sut = CreateSut();

        // Act
        var outcome = await sut.Stage(Url, Submitter("auth0|a"), new IndexingContext(), new SubmitOptions(null, true));

        // Assert
        outcome.Kind.Should().Be(StageOutcomeKind.Staged);
        var hold = outcome.Submission!.Scraped.Language!.Hold!;
        hold.Code.Should().Be("fr");
        hold.Signals.Should().ContainSingle().Which.Excerpt.Should().Be("Bonjour");
    }

    [Fact(DisplayName =
        "an enrich or already-exists result has no plan, so it stays immediate and is not staged")]
    public async Task EnrichStaysImmediate()
    {
        // Arrange
        var sut = CreateSut();

        // Act
        var outcome = await sut.Stage(Url, Submitter("auth0|a"), new IndexingContext(), new SubmitOptions(null, true));

        // Assert
        outcome.Kind.Should().Be(StageOutcomeKind.Immediate);
        _submitCalls.Should().HaveCount(2);
        _submitCalls[0].PlanOnly.Should().BeTrue();
        _submitCalls[1].PlanOnly.Should().BeFalse();
        _repository.Verify(x => x.Save(It.IsAny<StagedSubmission>()), Times.Never);
    }

    [Fact(DisplayName =
        "a BBC /news/ page is rejected on the stage path before anything is categorised, staged or submitted")]
    public async Task BbcNewsPageIsRejected()
    {
        // Arrange
        var sut = CreateSut();

        // Act
        var outcome = await sut.Stage(
            new Uri("https://www.bbc.co.uk/news/articles/c0abcdef"),
            Submitter("auth0|a"),
            new IndexingContext(),
            new SubmitOptions(null, true));

        // Assert
        outcome.Kind.Should().Be(StageOutcomeKind.Rejected);
        outcome.RejectionMessage.Should().NotBeNullOrWhiteSpace();
        _submitCalls.Should().BeEmpty();
        _repository.Verify(x => x.Save(It.IsAny<StagedSubmission>()), Times.Never);
        _categoriser.Verify(x => x.Categorise(
            It.IsAny<Podcast?>(), It.IsAny<Uri>(), It.IsAny<IndexingContext>(),
            It.IsAny<bool>(), It.IsAny<NonPodcastServiceItemMetaData?>(), It.IsAny<bool>()), Times.Never);
    }

    [Fact(DisplayName =
        "a Netflix series hub is rejected on the stage path by the guess, and nothing is staged")]
    public async Task NetflixSeriesHubIsRejected()
    {
        // Arrange
        var sut = CreateSut();

        // Act
        var outcome = await sut.Stage(
            new Uri("https://www.netflix.com/title/80000000"),
            Submitter("auth0|a"),
            new IndexingContext(),
            new SubmitOptions(null, true));

        // Assert
        outcome.Kind.Should().Be(StageOutcomeKind.Rejected);
        outcome.RejectionMessage.Should().Be(NetflixSeriesHubSubmitRejection.Message);
        _repository.Verify(x => x.Save(It.IsAny<StagedSubmission>()), Times.Never);
    }

    [Fact(DisplayName =
        "a second submit of the same URL by the same submitter returns the active staged item (idempotent) and writes nothing")]
    public async Task SameSubmitterDuplicateIsIdempotent()
    {
        // Arrange
        var existing = StagedItem("auth0|a", StagedSubmissionState.Staged);
        _repository.Setup(x => x.GetActiveByNormalisedUrl(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(AsyncItems(existing));
        var sut = CreateSut();

        // Act
        var outcome = await sut.Stage(Url, Submitter("auth0|a"), new IndexingContext(), new SubmitOptions(null, true));

        // Assert
        outcome.Kind.Should().Be(StageOutcomeKind.AlreadyStaged);
        outcome.Submission.Should().BeSameAs(existing);
        _repository.Verify(x => x.Save(It.IsAny<StagedSubmission>()), Times.Never);
        _submitCalls.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "a duplicate of an active item staged by another submitter returns stagedByOther with the id only, not the other submitter")]
    public async Task OtherSubmitterDuplicateIsStagedByOther()
    {
        // Arrange
        var existing = StagedItem("auth0|someone-else", StagedSubmissionState.AwaitingSupervisorReview);
        _repository.Setup(x => x.GetActiveByNormalisedUrl(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(AsyncItems(existing));
        var sut = CreateSut();

        // Act
        var outcome = await sut.Stage(Url, Submitter("auth0|a"), new IndexingContext(), new SubmitOptions(null, true));

        // Assert
        outcome.Kind.Should().Be(StageOutcomeKind.StagedByOther);
        outcome.StagedSubmissionId.Should().Be(existing.Id);
        outcome.Submission.Should().BeNull();
        _repository.Verify(x => x.Save(It.IsAny<StagedSubmission>()), Times.Never);
    }

    [Fact(DisplayName =
        "a URL is matched for duplicates by its normalised form, so a share-tracking parameter does not make a second staged item")]
    public async Task DuplicateLookupUsesNormalisedUrl()
    {
        // Arrange
        var sut = CreateSut();

        // Act
        await sut.Stage(
            new Uri("https://open.spotify.com/episode/4abcXYZ/?si=other&utm_source=x"),
            Submitter("auth0|a"),
            new IndexingContext(),
            new SubmitOptions(null, true));

        // Assert
        _repository.Verify(x => x.GetActiveByNormalisedUrl(
            "https://open.spotify.com/episode/4abcXYZ", It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact(DisplayName =
        "the normalised URL keeps a YouTube watch id and drops share-tracking parameters and the fragment")]
    public void NormaliserKeepsYouTubeIdAndDropsTracking()
    {
        // Arrange
        StagedSubmissionUrlNormaliser.Normalise(new Uri("https://www.youtube.com/watch?v=abc123&si=zzz#t=10"))
            .Should().Be("https://www.youtube.com/watch?v=abc123");
        StagedSubmissionUrlNormaliser.Normalise(new Uri("HTTPS://WWW.Example.com/Path/Keeps/Case/"))
            .Should().Be("https://www.example.com/Path/Keeps/Case");
    }

    [Fact(DisplayName = "get returns the stored staged item by id, or null once it has been purged")]
    public async Task GetReturnsStoredItem()
    {
        // Arrange
        var item = StagedItem("auth0|a", StagedSubmissionState.Staged);
        _repository.Setup(x => x.GetById(item.Id, It.IsAny<CancellationToken>())).ReturnsAsync(item);
        var sut = CreateSut();

        // Act
        (await sut.Get(item.Id)).Should().BeSameAs(item);
        (await sut.Get(Guid.NewGuid())).Should().BeNull();
    }

    [Fact(DisplayName = "list of mine returns only the submitter's items, filtered by state when a state is given")]
    public async Task ListMineFiltersBySubmitterAndState()
    {
        // Arrange
        var staged = StagedItem("auth0|a", StagedSubmissionState.Staged);
        var discarded = StagedItem("auth0|a", StagedSubmissionState.Discarded);
        _repository.Setup(x => x.GetBySubmitter("auth0|a", It.IsAny<CancellationToken>()))
            .Returns(AsyncItems(staged, discarded));
        var sut = CreateSut();

        // Act
        var all = await sut.List(state: null, submitterSubject: "auth0|a");
        var onlyStaged = await sut.List(StagedSubmissionState.Staged, "auth0|a");

        // Assert
        all.Should().HaveCount(2);
        onlyStaged.Should().ContainSingle().Which.Should().BeSameAs(staged);
    }

    [Fact(DisplayName = "list by state without a submitter reads the state index, not every submitter's items")]
    public async Task ListByStateReadsAllSubmittersInState()
    {
        // Arrange
        var item = StagedItem("auth0|b", StagedSubmissionState.AwaitingSupervisorReview);
        _repository.Setup(x => x.GetAll()).Returns(AsyncItems(item, StagedItem("auth0|c", StagedSubmissionState.Committed)));
        var sut = CreateSut();

        // Act
        var result = await sut.List(StagedSubmissionState.AwaitingSupervisorReview, submitterSubject: null);

        // Assert
        result.Should().ContainSingle().Which.Should().BeSameAs(item);
    }

    [Fact(DisplayName = "discarding an active item records the reason, moves it to Discarded and keeps the 7-day finished ttl")]
    public async Task DiscardRecordsReasonAndFinishes()
    {
        // Arrange
        var item = StagedItem("auth0|a", StagedSubmissionState.Staged);
        item.ETag = "\"etag-1\"";
        _repository.Setup(x => x.GetById(item.Id, It.IsAny<CancellationToken>())).ReturnsAsync(item);
        _repository.Setup(x => x.TryReplace(item, "\"etag-1\"", It.IsAny<CancellationToken>()))
            .ReturnsAsync("\"etag-2\"");
        var sut = CreateSut();

        // Act
        var outcome = await sut.Discard(item.Id, "  duplicate of an existing episode  ");

        // Assert
        outcome.Should().Be(DiscardOutcome.Discarded);
        item.State.Should().Be(StagedSubmissionState.Discarded);
        item.DiscardReason.Should().Be("duplicate of an existing episode");
        StagedSubmissionTtl.SecondsFor(item.State).Should().Be(StagedSubmissionTtl.FinishedSeconds);
    }

    [Fact(DisplayName = "discarding needs a non-blank reason and writes nothing without one")]
    public async Task DiscardNeedsReason()
    {
        // Arrange
        var sut = CreateSut();

        // Act
        (await sut.Discard(Guid.NewGuid(), "   ")).Should().Be(DiscardOutcome.ReasonRequired);
        // Assert
        _repository.Verify(x => x.TryReplace(It.IsAny<StagedSubmission>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact(DisplayName = "discarding an item that is already committed or discarded is refused and changes nothing")]
    public async Task DiscardRefusesFinishedItem()
    {
        // Arrange
        var committed = StagedItem("auth0|a", StagedSubmissionState.Committed);
        committed.ETag = "\"etag-1\"";
        _repository.Setup(x => x.GetById(committed.Id, It.IsAny<CancellationToken>())).ReturnsAsync(committed);
        var sut = CreateSut();

        // Act
        (await sut.Discard(committed.Id, "late")).Should().Be(DiscardOutcome.AlreadyFinished);
        // Assert
        committed.State.Should().Be(StagedSubmissionState.Committed);
        _repository.Verify(x => x.TryReplace(It.IsAny<StagedSubmission>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact(DisplayName = "discarding an unknown id reports not found")]
    public async Task DiscardUnknownIdIsNotFound()
    {
        // Arrange
        _repository.Setup(x => x.GetById(It.IsAny<Guid>(), It.IsAny<CancellationToken>())).ReturnsAsync((StagedSubmission?)null);
        var sut = CreateSut();

        // Act
        (await sut.Discard(Guid.NewGuid(), "gone")).Should().Be(DiscardOutcome.NotFound);
    }

    [Fact(DisplayName = "discarding reports a conflict when the item changed concurrently, so the caller reads it again")]
    public async Task DiscardConflictWhenChangedConcurrently()
    {
        // Arrange
        var item = StagedItem("auth0|a", StagedSubmissionState.Staged);
        item.ETag = "\"etag-1\"";
        _repository.Setup(x => x.GetById(item.Id, It.IsAny<CancellationToken>())).ReturnsAsync(item);
        _repository.Setup(x => x.TryReplace(item, "\"etag-1\"", It.IsAny<CancellationToken>())).ReturnsAsync((string?)null);
        var sut = CreateSut();

        // Act
        (await sut.Discard(item.Id, "dup")).Should().Be(DiscardOutcome.Conflict);
    }

    private StagedSubmissionService CreateSut(bool enabled = true) => new(
        _repository.Object,
        _submitter.Object,
        _categoriser.Object,
        _router.Object,
        Options.Create(new SubmitStagingOptions { Enabled = enabled }));

    private SubmitResult PlannedResult()
    {
        var episode = new Episode { Title = "A planned episode", Description = "Desc" };
        return new SubmitResult(
            SubmitResultState.None,
            SubmitResultState.None,
            Plan: SubmitPlan.Of(new SubmitPlanSaveEpisode(episode)));
    }

    private static StagedSubmissionSubmitter Submitter(string subject) =>
        new() { Subject = subject, Permission = "curate" };

    private static StagedSubmission StagedItem(string subject, StagedSubmissionState state) => new()
    {
        Id = Guid.NewGuid(),
        State = state,
        SubmittedUrl = Url,
        NormalisedUrls = [EpisodeUrl],
        Submitter = Submitter(subject),
    };

    private static async IAsyncEnumerable<StagedSubmission> AsyncItems(params StagedSubmission[] items)
    {
        foreach (var item in items)
        {
            yield return item;
        }
    }
}
