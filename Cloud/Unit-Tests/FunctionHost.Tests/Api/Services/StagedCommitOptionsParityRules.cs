using Api.Models;
using Api.Services.SubmitUrl;
using FluentAssertions;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Models.ContentKinds;
using RedditPodcastPoster.Models.Languages;
using RedditPodcastPoster.Models.StagedSubmissions;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.PodcastServices.Abstractions.Models;
using RedditPodcastPoster.UrlSubmission.Models;
using RedditPodcastPoster.UrlSubmission.Staging;
using RedditPodcastPoster.UrlSubmission.Submitters;
using Xunit;

namespace FunctionHost.Tests.Api.Services;

/// <summary>
/// #1701 parity: for the same URL, owner knowledge, language answer and stored supported-language list, the staged
/// commit writer and the immediate Submit URL hand the submitter the same gate and match options. Non-production
/// fixtures only; no catalogue or production data is read.
/// </summary>
public class StagedCommitOptionsParityRules
{
    private static readonly Uri Url = new("https://open.spotify.com/episode/4abcXYZ?si=share");

    private readonly AutoMocker _immediate = new();
    private readonly AutoMocker _staged = new();
    private readonly List<SubmitOptions> _immediateOptions = [];
    private readonly List<SubmitOptions> _stagedOptions = [];

    public StagedCommitOptionsParityRules()
    {
        Capture(_immediate, _immediateOptions);
        Capture(_staged, _stagedOptions);
        var config = new SupportedLanguagesConfig
        {
            Languages = [new SupportedLanguage { Code = "fr", Name = "French" }, new SupportedLanguage { Code = "de", Name = "German" }]
        };
        _immediate.GetMock<ILookupRepository>().Setup(x => x.GetSupportedLanguagesConfig()).ReturnsAsync(config);
        _staged.GetMock<ILookupRepository>().Setup(x => x.GetSupportedLanguagesConfig()).ReturnsAsync(config);
    }

    private static void Capture(AutoMocker mocker, List<SubmitOptions> sink) =>
        mocker.GetMock<IUrlSubmitter>()
            .Setup(x => x.Submit(It.IsAny<Uri>(), It.IsAny<IndexingContext>(), It.IsAny<SubmitOptions>()))
            .Callback<Uri, IndexingContext, SubmitOptions>((_, _, options) => sink.Add(options))
            .ReturnsAsync(new SubmitResult(SubmitResultState.None, SubmitResultState.None));

    [Theory(DisplayName =
        "for a link whose owner is known and a link whose owner is unknown, a staged commit's MatchOtherServices, language gate, supported-language list and language answer equal the immediate submit's (#1701)")]
    [InlineData(true, "continue")]
    [InlineData(true, "cancel")]
    [InlineData(true, null)]
    [InlineData(false, "continue")]
    [InlineData(false, "add")]
    [InlineData(false, null)]
    public async Task StagedCommitOptionsEqualImmediateSubmitOptions(bool ownerKnown, string? languageAnswer)
    {
        // Arrange
        var podcastId = Guid.NewGuid();
        await _immediate.CreateInstance<SubmitUrlService>().SubmitAsync(
            new SubmitUrlRequest
            {
                Url = Url, PodcastId = ownerKnown ? podcastId : null, LanguageDecision = languageAnswer
            },
            CancellationToken.None);
        var request = new StagedCommitWriteRequest(
            Url,
            new IndexingContext(),
            new StagedSubmissionDecision
            {
                Kind = ContentKind.Episode, ParentKind = StagedSubmissionParentKind.Podcast, Language = languageAnswer
            },
            ownerKnown ? podcastId : Guid.NewGuid(),
            NewParent: !ownerKnown,
            ChildId: Guid.NewGuid(),
            ChildTitle: null,
            ChildDescription: null,
            NewParentName: ownerKnown ? null : "New podcast");

        // Act
        await _staged.CreateInstance<StagedSubmissionCommitWriter>().Write(request);

        // Assert
        var immediate = _immediateOptions.Should().ContainSingle().Subject;
        var staged = _stagedOptions.Should().ContainSingle().Subject;
        staged.MatchOtherServices.Should().Be(immediate.MatchOtherServices);
        staged.EnforceLanguageGate.Should().Be(immediate.EnforceLanguageGate);
        staged.SupportedLanguageCodes.Should().Equal(immediate.SupportedLanguageCodes!);
        staged.LanguageChoice.Should().Be(immediate.LanguageChoice);
        staged.MatchOtherServices.Should().BeTrue();
        staged.SupportedLanguageCodes.Should().BeEquivalentTo("fr", "de");
    }
}
