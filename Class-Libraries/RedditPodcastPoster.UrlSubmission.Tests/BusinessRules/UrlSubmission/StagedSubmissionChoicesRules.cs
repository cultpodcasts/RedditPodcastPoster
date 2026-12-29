using AutoFixture;
using FluentAssertions;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.StagedSubmissions;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.UrlSubmission.Staging;
using Xunit;

namespace RedditPodcastPoster.UrlSubmission.Tests.BusinessRules.UrlSubmission;

/// <summary>Curator choices on a staged item (#2253): who saves them, what is stored, and what they do to the episode.</summary>
public class StagedSubmissionChoicesRules
{
    private readonly AutoMocker _mocker = new();
    private readonly Fixture _fixture = new();
    private readonly DomainTestFixture _domain = new();
    private readonly string _etag;
    private readonly string _submitter;
    private StagedSubmission _document;

    public StagedSubmissionChoicesRules()
    {
        _etag = _fixture.Create<string>();
        _submitter = _fixture.Create<string>();
        _document = Staged();
        _mocker.GetMock<IStagedSubmissionRepository>()
            .Setup(x => x.GetById(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => _document);
        _mocker.GetMock<IStagedSubmissionRepository>()
            .Setup(x => x.TryReplace(It.IsAny<StagedSubmission>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(_fixture.Create<string>());
    }

    [Fact(DisplayName = "saved choices are trimmed and de-duplicated, comma lists of search terms become single terms, and English is stored as en")]
    public async Task choices_are_cleaned_before_saving()
    {
        // Arrange
        var subject = _fixture.Create<string>();
        var first = _fixture.Create<string>();
        var second = _fixture.Create<string>();

        // Act
        var result = await Set(new StagedSubmissionChoices
        {
            AddSubjects = [$" {subject} ", subject.ToUpperInvariant(), " "],
            SearchTerms = [$"{first}, {second}", first],
            Language = " en-GB "
        }, Curator());

        // Assert
        result.Outcome.Should().Be(SetChoicesOutcome.Saved);
        _document.Choices!.AddSubjects.Should().Equal(subject);
        _document.Choices.SearchTerms.Should().Equal(first, second);
        _document.Choices.Language.Should().Be("en");
    }

    [Fact(DisplayName = "saving empty choices clears the ones on the item")]
    public async Task empty_choices_clear()
    {
        // Arrange
        _document.Choices = new StagedSubmissionChoices { KeepAsPodcast = true };

        // Act
        var result = await Set(new StagedSubmissionChoices(), Curator());

        // Assert
        result.Outcome.Should().Be(SetChoicesOutcome.Saved);
        _document.Choices.Should().BeNull();
    }

    [Fact(DisplayName = "an unsupported language, or a subject both added and removed, is refused and nothing is saved")]
    public async Task invalid_choices_are_refused()
    {
        // Arrange
        var subject = _fixture.Create<string>();

        // Act
        var language = await Set(new StagedSubmissionChoices { Language = _fixture.Create<string>() }, Curator());
        var both = await Set(new StagedSubmissionChoices { AddSubjects = [subject], RemoveSubjects = [subject] }, Curator());

        // Assert
        language.Outcome.Should().Be(SetChoicesOutcome.Invalid);
        both.Outcome.Should().Be(SetChoicesOutcome.Invalid);
        VerifyNothingSaved();
    }

    [Theory(DisplayName =
        "on a supervised submitter's item only a named supervisor or an admin who curates saves choices; other curators are refused")]
    [InlineData(true, false, SetChoicesOutcome.Saved)]
    [InlineData(false, true, SetChoicesOutcome.Saved)]
    [InlineData(false, false, SetChoicesOutcome.NotPermitted)]
    public async Task supervised_items_need_the_supervisor(bool named, bool admin, SetChoicesOutcome expected)
    {
        // Arrange
        var actor = Curator() with { IsSupervisor = true, IsAdmin = admin };
        _document = Staged(supervised: true);
        _document.Submitter.SupervisorSubjects = [named ? actor.Subject : _fixture.Create<string>()];

        // Act
        var result = await Set(new StagedSubmissionChoices { KeepAsPodcast = true }, actor);

        // Assert
        result.Outcome.Should().Be(expected);
    }

    [Theory(DisplayName = "a caller who does not curate cannot save choices; another submitter's item is not found")]
    [InlineData(true, SetChoicesOutcome.NotPermitted)]
    [InlineData(false, SetChoicesOutcome.NotFound)]
    public async Task non_curators_cannot_save(bool own, SetChoicesOutcome expected)
    {
        // Arrange
        var actor = new StagedSubmissionActor(own ? _submitter : _fixture.Create<string>(), IsCurator: false);

        // Act
        var result = await Set(new StagedSubmissionChoices { KeepAsPodcast = true }, actor);

        // Assert
        result.Outcome.Should().Be(expected);
        VerifyNothingSaved();
    }

    [Theory(DisplayName = "choices cannot change once the item is being committed or is finished")]
    [InlineData(StagedSubmissionState.Committing)]
    [InlineData(StagedSubmissionState.Committed)]
    [InlineData(StagedSubmissionState.Discarded)]
    public async Task finished_items_are_not_editable(StagedSubmissionState state)
    {
        // Arrange
        _document.State = state;

        // Act
        var result = await Set(new StagedSubmissionChoices { KeepAsPodcast = true }, Curator());

        // Assert
        result.Outcome.Should().Be(SetChoicesOutcome.NotEditable);
        VerifyNothingSaved();
    }

    [Fact(DisplayName = "choices sent with a stale ETag are a conflict and nothing is saved")]
    public async Task stale_etag_is_a_conflict()
    {
        // Arrange
        var sut = _mocker.CreateInstance<StagedSubmissionChoicesService>();

        // Act
        var result = await sut.Set(_document.Id, _fixture.Create<string>(),
            new StagedSubmissionChoices { KeepAsPodcast = true }, Curator());

        // Assert
        result.Outcome.Should().Be(SetChoicesOutcome.Conflict);
        VerifyNothingSaved();
    }

    [Fact(DisplayName = "keep as podcast and picked search terms are added to the episode, keeping the terms it already has")]
    public void keep_as_podcast_and_search_terms_apply()
    {
        // Arrange
        var held = _fixture.Create<string>();
        var picked = _fixture.Create<string>();
        var episode = _domain.CreateEpisode(x => x.SearchTerms = held);

        // Act
        new StagedSubmissionChoices { KeepAsPodcast = true, SearchTerms = [picked, held] }.ApplyTo(episode);

        // Assert
        episode.KeepAsPodcast.Should().BeTrue();
        episode.SearchTerms.Should().Be($"{held}, {picked}");
    }

    [Fact(DisplayName =
        "added subjects join the matched ones; removed subjects are dropped and remembered, even ones not matched yet")]
    public void subjects_apply()
    {
        // Arrange
        var kept = _fixture.Create<string>();
        var dropped = _fixture.Create<string>();
        var unmatched = _fixture.Create<string>();
        var added = _fixture.Create<string>();
        var episode = _domain.CreateEpisode(x => x.Subjects = [kept, dropped]);

        // Act
        new StagedSubmissionChoices { AddSubjects = [added], RemoveSubjects = [dropped, unmatched] }.ApplyTo(episode);

        // Assert
        episode.Subjects.Should().Equal(kept, added);
        episode.RemovedSubjects.Should().BeEquivalentTo(dropped, unmatched);
    }

    [Theory(DisplayName = "a chosen language replaces the episode's, English is stored as none, and no choice leaves it alone")]
    [InlineData("fr", "de", "de")]
    [InlineData("fr", "en", null)]
    [InlineData("fr", null, "fr")]
    public void language_applies(string held, string? chosen, string? expected)
    {
        // Arrange
        var episode = _domain.CreateEpisode(x => x.Language = held);

        // Act
        new StagedSubmissionChoices { Language = chosen }.ApplyTo(episode);

        // Assert
        episode.Language.Should().Be(expected);
    }

    private Task<SetChoicesResult> Set(StagedSubmissionChoices choices, StagedSubmissionActor actor) =>
        _mocker.CreateInstance<StagedSubmissionChoicesService>().Set(_document.Id, _etag, choices, actor);

    private StagedSubmissionActor Curator() => new(_fixture.Create<string>(), IsCurator: true);

    private StagedSubmission Staged(bool supervised = false) => new()
    {
        Id = _fixture.Create<Guid>(),
        State = StagedSubmissionState.Staged,
        SubmittedUrl = _fixture.Create<Uri>(),
        Submitter = new StagedSubmissionSubmitter
        {
            Subject = _submitter,
            Permission = supervised ? "curate:supervised" : "submit",
            Supervised = supervised
        },
        Scraped = new StagedSubmissionScrapedItem(),
        ETag = _etag
    };

    private void VerifyNothingSaved() => _mocker.GetMock<IStagedSubmissionRepository>().Verify(
        x => x.TryReplace(It.IsAny<StagedSubmission>(), It.IsAny<string>(), It.IsAny<CancellationToken>()),
        Times.Never);
}
