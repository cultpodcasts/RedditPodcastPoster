using AutoFixture;
using FluentAssertions;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Models.ContentKinds;
using RedditPodcastPoster.Models.Languages;
using RedditPodcastPoster.Models.StagedSubmissions;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.PodcastServices.Abstractions.Models;
using RedditPodcastPoster.UrlSubmission.Languages;
using RedditPodcastPoster.UrlSubmission.Models;
using RedditPodcastPoster.UrlSubmission.Planning;
using RedditPodcastPoster.UrlSubmission.Services;
using RedditPodcastPoster.UrlSubmission.Staging;
using RedditPodcastPoster.UrlSubmission.Submitters;
using Xunit;

namespace RedditPodcastPoster.UrlSubmission.Tests.BusinessRules.UrlSubmission;

/// <summary>
/// #1701: a staged commit gates language exactly as the immediate submit does. Every <see cref="SubmitOptions"/> the
/// commit writer builds carries the supported-language list from the same source as the immediate submit, and the real
/// <see cref="CatalogueLanguageGate"/> fed those options honours the curator's add / continue / cancel answer.
/// The ticket's "real catalogue" check is met with non-production fixtures only: a fake detector and a stored list.
/// </summary>
public class StagedSubmissionCommitLanguageGateRules
{
    private static readonly Uri EpisodeUrl = new("https://open.spotify.com/episode/4abcXYZ?si=share");

    private readonly AutoMocker _mocker = new();
    private readonly Fixture _fixture = new();
    private readonly List<SubmitOptions> _submitOptions = [];

    public StagedSubmissionCommitLanguageGateRules()
    {
        _mocker.GetMock<IUrlSubmitter>()
            .Setup(x => x.Submit(It.IsAny<Uri>(), It.IsAny<IndexingContext>(), It.IsAny<SubmitOptions>()))
            .Callback<Uri, IndexingContext, SubmitOptions>((_, _, options) => _submitOptions.Add(options))
            .ReturnsAsync(new SubmitResult(SubmitResultState.None, SubmitResultState.None));
        _mocker.GetMock<ICatalogueParentFromOwnerCreator>()
            .Setup(x => x.Create(It.IsAny<CreateParentFromOwnerRequest>(), It.IsAny<IndexingContext>(),
                It.IsAny<SubmitOptions>(), It.IsAny<CancellationToken>()))
            .Callback<CreateParentFromOwnerRequest, IndexingContext, SubmitOptions, CancellationToken>(
                (_, _, options, _) => _submitOptions.Add(options))
            .ReturnsAsync(new CreateParentFromOwnerResult(CreateParentFromOwnerOutcome.Created));
    }

    private void StoreSupported(params string[] codes) =>
        _mocker.GetMock<ILookupRepository>()
            .Setup(x => x.GetSupportedLanguagesConfig())
            .ReturnsAsync(new SupportedLanguagesConfig
            {
                Languages = codes.Select(c => new SupportedLanguage { Code = c, Name = c }).ToList()
            });

    private StagedCommitWriteRequest Request(
        ContentKind kind,
        StagedSubmissionParentKind parentKind,
        bool newParent,
        string? language = null) => new(
        EpisodeUrl,
        new IndexingContext(),
        new StagedSubmissionDecision { Kind = kind, ParentKind = parentKind, Language = language },
        _fixture.Create<Guid>(),
        newParent,
        _fixture.Create<Guid>(),
        ChildTitle: null,
        ChildDescription: null,
        NewParentName: newParent ? "New parent" : null);

    private async Task<SubmitOptions> OptionsFor(string path, string? language)
    {
        var sut = _mocker.CreateInstance<StagedSubmissionCommitWriter>();
        switch (path)
        {
            case "new-parent":
                await sut.Write(Request(ContentKind.TvShowEpisode, StagedSubmissionParentKind.TvShow, true, language));
                break;
            case "plan":
                await sut.Write(Request(ContentKind.Episode, StagedSubmissionParentKind.Podcast, false, language));
                break;
            default:
                await sut.AttachUrl(Request(ContentKind.Episode, StagedSubmissionParentKind.Podcast, false, language),
                    new Uri("https://podcasts.apple.com/gb/podcast/x/id1?i=2"));
                break;
        }

        return _submitOptions.First();
    }

    private CatalogueLanguageGate GateDetecting(string code) =>
        new(new FakeDetector(code), _mocker.GetMock<ISupportedLanguageRegistrar>().Object);

    private static Task<CatalogueLanguageAdmission> Admit(CatalogueLanguageGate gate, SubmitOptions options) =>
        gate.Evaluate(CatalogueLanguageTexts.From("Parent", null, "Episode", null, "Show", "Episode"), false, options);

    [Theory(DisplayName =
        "every SubmitOptions a staged commit builds (new parent, plan, attach) enforces the language gate with the stored supported-language list, as the immediate submit does (#1701)")]
    [InlineData("new-parent")]
    [InlineData("plan")]
    [InlineData("attach")]
    public async Task EveryStagedCommitOptionSetCarriesTheStoredSupportedLanguages(string path)
    {
        // Arrange
        StoreSupported("fr", "de");

        // Act
        var options = await OptionsFor(path, null);

        // Assert
        options.EnforceLanguageGate.Should().BeTrue();
        options.SupportedLanguageCodes.Should().BeEquivalentTo("fr", "de");
    }

    [Theory(DisplayName =
        "with no stored supported-language list a staged commit falls back to the default list, exactly as the immediate submit does (#1701)")]
    [InlineData("new-parent")]
    [InlineData("plan")]
    [InlineData("attach")]
    public async Task NoStoredListFallsBackToTheDefaultList(string path)
    {
        // Arrange
        // (no stored list)

        // Act
        var options = await OptionsFor(path, null);

        // Assert
        options.SupportedLanguageCodes.Should().BeEquivalentTo(
            SupportedLanguagesConfig.CreateDefault().Languages.Select(l => l.Code));
        options.SupportedLanguageCodes.Should().NotBeEmpty();
    }

    [Theory(DisplayName =
        "a non-English episode in a supported language is admitted on staged commit without a prompt, as on the immediate submit (#1701)")]
    [InlineData("new-parent")]
    [InlineData("plan")]
    [InlineData("attach")]
    public async Task SupportedNonEnglishLanguageIsAdmitted(string path)
    {
        // Arrange
        StoreSupported("fr");
        var options = await OptionsFor(path, null);

        // Act
        var admission = await Admit(GateDetecting("fr"), options);

        // Assert
        admission.Hold.Should().BeFalse();
    }

    [Theory(DisplayName =
        "a non-English episode in an unsupported language holds on staged commit until the curator answers, as on the immediate submit (#1701)")]
    [InlineData("new-parent")]
    [InlineData("plan")]
    [InlineData("attach")]
    public async Task UnsupportedLanguageHoldsUntilAnswered(string path)
    {
        // Arrange
        StoreSupported("fr");
        var options = await OptionsFor(path, null);

        // Act
        var admission = await Admit(GateDetecting("sw"), options);

        // Assert
        admission.Hold.Should().BeTrue();
        admission.Prompt!.Code.Should().Be("sw");
    }

    [Theory(DisplayName =
        "the curator's continue, cancel and add answers on an unsupported language are honoured on staged commit as on the immediate submit: continue proceeds, cancel holds, add registers the language (#1701)")]
    [InlineData("new-parent", "continue", false, false)]
    [InlineData("plan", "continue", false, false)]
    [InlineData("attach", "continue", false, false)]
    [InlineData("new-parent", "cancel", true, false)]
    [InlineData("plan", "cancel", true, false)]
    [InlineData("attach", "cancel", true, false)]
    [InlineData("new-parent", "add", false, true)]
    [InlineData("plan", "add", false, true)]
    [InlineData("attach", "add", false, true)]
    public async Task CuratorAnswerIsHonoured(string path, string answer, bool expectHold, bool expectRegistered)
    {
        // Arrange
        StoreSupported("fr");
        var options = await OptionsFor(path, answer);

        // Act
        var admission = await Admit(GateDetecting("sw"), options);

        // Assert
        admission.Hold.Should().Be(expectHold);
        _mocker.GetMock<ISupportedLanguageRegistrar>().Verify(r => r.RegisterAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()),
            expectRegistered ? Times.Once : Times.Never);
    }

    private sealed class FakeDetector(string code) : ICatalogueLanguageDetector
    {
        public CatalogueLanguageDetection Detect(CatalogueLanguageTexts texts) =>
            new(code, code == "sw" ? "Swahili" : code, []);
    }
}
