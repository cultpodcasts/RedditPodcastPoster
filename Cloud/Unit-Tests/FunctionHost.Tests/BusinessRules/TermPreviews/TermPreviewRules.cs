using System.Net;
using System.Text.Json;
using Api.Dtos;
using Api.Handlers;
using Api.Handlers.EliminationTerms;
using Api.Handlers.TitleCasingRules;
using Api.Models;
using Api.Services.TitleCasingRules;
using FluentAssertions;
using Microsoft.Azure.Functions.Worker.Http;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.TitleCasing;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.Text.Models;
using Xunit;
using EliminationTermsDocument = RedditPodcastPoster.Models.Subjects.EliminationTerms;
using HttpTestHelpers = FunctionHost.Tests.Api.HttpTestHelpers;

namespace FunctionHost.Tests.BusinessRules.TermPreviews;

/// <summary>#2167: a trial run of a term change reports what the write would do and saves nothing.</summary>
public class TermPreviewRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly AutoMocker _mocker = new();

    private static IHandlerContext Context() =>
        new HandlerContext(HttpTestHelpers.CreateRequestResponse("POST").Item1.Object, null);

    private static async Task<JsonElement> BodyOf(HttpResponseData response)
    {
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Body.Position = 0;
        using var document = await JsonDocument.ParseAsync(response.Body);
        return document.RootElement.Clone();
    }

    private static string[] Strings(JsonElement body, string property) =>
        body.GetProperty(property).EnumerateArray().Select(x => x.GetString()!).ToArray();

    private void ArrangeTerms(params string[] terms) =>
        _mocker.GetMock<IEliminationTermsRepository>()
            .Setup(x => x.Get())
            .ReturnsAsync(new EliminationTermsDocument { Terms = [.. terms] });

    private void VerifyNoTermWrite()
    {
        var repository = _mocker.GetMock<IEliminationTermsRepository>();
        repository.Invocations.Should().OnlyContain(x => x.Method.Name == nameof(IEliminationTermsRepository.Get));
    }

    [Fact(DisplayName = "Previewing a new elimination term reports the entry that would be added and saves nothing.")]
    public async Task add_preview_reports_the_new_entry()
    {
        // Arrange
        var existing = _fixture.CreateTitle().ToLowerInvariant();
        var term = _fixture.CreateTitle();
        ArrangeTerms(existing);

        // Act
        var body = await BodyOf(await _mocker.CreateInstance<PostEliminationTermPreviewHandler>()
            .Handle(Context(), new AddEliminationTermRequest { Term = $"  {term} " }, CancellationToken.None));

        // Assert
        body.GetProperty("wouldChange").GetBoolean().Should().BeTrue();
        Strings(body, "added").Should().Equal(term.ToLowerInvariant());
        Strings(body, "removed").Should().BeEmpty();
        body.GetProperty("countAfter").GetInt32().Should().Be(2);
        VerifyNoTermWrite();
    }

    [Fact(DisplayName = "Previewing the removal of a listed term reports it, and of an unlisted one reports no change.")]
    public async Task remove_preview_reports_the_entry()
    {
        // Arrange
        var term = _fixture.CreateTitle().ToLowerInvariant();
        ArrangeTerms(term);
        var sut = _mocker.CreateInstance<PostEliminationTermDeletePreviewHandler>();

        // Act
        var listed = await BodyOf(await sut.Handle(Context(), term.ToUpperInvariant(), CancellationToken.None));
        var unlisted = await BodyOf(await sut.Handle(Context(), _fixture.CreateYouTubeId(), CancellationToken.None));

        // Assert
        Strings(listed, "removed").Should().Equal(term);
        unlisted.GetProperty("wouldChange").GetBoolean().Should().BeFalse();
        unlisted.GetProperty("wouldBeAccepted").GetBoolean().Should().BeTrue();
        VerifyNoTermWrite();
    }

    [Fact(DisplayName = "An elimination term the add would refuse as too short is refused by its preview.")]
    public async Task add_preview_refuses_what_the_write_refuses()
    {
        // Arrange
        ArrangeTerms();

        // Act
        var response = await _mocker.CreateInstance<PostEliminationTermPreviewHandler>()
            .Handle(Context(), new AddEliminationTermRequest { Term = "ab" }, CancellationToken.None);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    private KnownTermEntry ArrangeKnownTerm()
    {
        var entry = new KnownTermEntry { Literal = "NASA", Pattern = @"\bNASA\b", Options = "IgnoreCase" };
        _mocker.GetMock<ILanguageTitleCasingRulesRepository>()
            .Setup(x => x.Get("fr"))
            .ReturnsAsync(() => new NonEnglishTitleCasingRulesDocument
            {
                Language = "fr",
                KnownTerms = [entry]
            });
        _mocker.Use<ITitleCasingRulesUpdateService>(_mocker.CreateInstance<TitleCasingRulesUpdateService>());
        return entry;
    }

    private void VerifyNoCasingWrite() =>
        _mocker.GetMock<ILanguageTitleCasingRulesRepository>()
            .Verify(x => x.Save(It.IsAny<TitleCasingRulesDocument>()), Times.Never);

    [Fact(DisplayName = "Previewing a known-term change reports the entry before and after and saves nothing.")]
    public async Task known_term_preview_reports_before_and_after()
    {
        // Arrange
        var entry = ArrangeKnownTerm();
        var command = new TitleCasingRulesLanguageKnownTermAdd(
            "fr", new KnownTermUpdate { Literal = "nasa", Pattern = @"\bnasa\b", Options = "IgnoreCase" });

        // Act
        var body = await BodyOf(await _mocker.CreateInstance<PostKnownTermPreviewHandler>()
            .Handle(Context(), command, CancellationToken.None));

        // Assert
        body.GetProperty("wouldChange").GetBoolean().Should().BeTrue();
        body.GetProperty("before").GetProperty("pattern").GetString().Should().Be(entry.Pattern);
        body.GetProperty("after").GetProperty("pattern").GetString().Should().Be(@"\bnasa\b");
        VerifyNoCasingWrite();
    }

    [Fact(DisplayName = "Previewing the removal of an unlisted known term says it would be refused, as the write would.")]
    public async Task known_term_delete_preview_refuses_an_unlisted_literal()
    {
        // Arrange
        ArrangeKnownTerm();
        var command = new TitleCasingRulesLanguageKnownTermDelete("fr", _fixture.CreateYouTubeId());

        // Act
        var body = await BodyOf(await _mocker.CreateInstance<PostKnownTermDeletePreviewHandler>()
            .Handle(Context(), command, CancellationToken.None));

        // Assert
        body.GetProperty("wouldBeAccepted").GetBoolean().Should().BeFalse();
        body.GetProperty("wouldChange").GetBoolean().Should().BeFalse();
        body.GetProperty("error").GetString().Should().NotBeEmpty();
        VerifyNoCasingWrite();
    }
}
