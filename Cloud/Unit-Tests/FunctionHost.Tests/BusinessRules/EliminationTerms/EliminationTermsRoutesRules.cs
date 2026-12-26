using System.Net;
using System.Text.Json;
using Api.Configuration;
using Api.Controllers;
using Api.Dtos;
using Api.Factories;
using Api.Handlers;
using Api.Handlers.EliminationTerms;
using Api.Services.EliminationTerms;
using Azure.Diagnostics;
using FluentAssertions;
using Microsoft.Azure.Functions.Worker.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Auth0.Models;
using EliminationTermsDocument = RedditPodcastPoster.Models.Subjects.EliminationTerms;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.Persistence.Repositories;
using Xunit;
using HttpTestHelpers = FunctionHost.Tests.Api.HttpTestHelpers;

namespace FunctionHost.Tests.BusinessRules.EliminationTerms;

/// <summary>
/// #1975: curator routes to list, add and remove elimination terms. Drives the real handlers and the real
/// <see cref="EliminationTermsRepository"/> over an in-memory ETag-aware lookup store.
/// </summary>
public class EliminationTermsRoutesRules
{
    private readonly InMemoryLookups _lookups = new();
    private readonly EliminationTermsRepository _repository;

    public EliminationTermsRoutesRules()
    {
        _repository = new EliminationTermsRepository(_lookups.Mock.Object, NullLogger<EliminationTermsRepository>.Instance);
    }

    private static async Task<string> BodyOf(HttpResponseData response)
    {
        response.Body.Position = 0;
        using var reader = new StreamReader(response.Body, leaveOpen: true);
        return await reader.ReadToEndAsync();
    }

    private static IHandlerContext Context() => new HandlerContext(HttpTestHelpers.CreateRequestResponse("POST").Item1.Object, null);

    private async Task<HttpResponseData> Add(string term) =>
        await new PostEliminationTermHandler(
            _repository, Mock.Of<IEliminationTermSweepQueue>(), NullLogger<PostEliminationTermHandler>.Instance).Handle(Context(),
            new AddEliminationTermRequest { Term = term }, CancellationToken.None);

    private async Task<HttpResponseData> Remove(string term) =>
        await new DeleteEliminationTermHandler(_repository).Handle(Context(), term, CancellationToken.None);

    private async Task<string[]> List()
    {
        var response = await new GetEliminationTermsHandler(_repository).Handle(Context(), CancellationToken.None);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var doc = JsonDocument.Parse(await BodyOf(response));
        return doc.RootElement.GetProperty("terms").EnumerateArray().Select(e => e.GetString()!).ToArray();
    }

    [Fact(DisplayName =
        "When a term is added, then it is stored trimmed and lower-cased, because PodcastFilter compares the stored term with a lower-cased title and a mixed-case term would never match.")]
    public async Task added_term_is_stored_lower_cased()
    {
        // Arrange
        // Act
        var response = await Add("  Bible STUDY ");

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.Accepted);
        _lookups.Stored!.Terms.Should().Equal("bible study");
    }

    [Fact(DisplayName =
        "When the same term is added again in a different case, then the list holds it once, because terms are de-duplicated case-insensitively and adding is idempotent.")]
    public async Task add_is_idempotent_and_case_insensitive()
    {
        // Arrange
        await Add("Alpha");
        var writesAfterFirst = _lookups.Writes;

        // Act
        var response = await Add("ALPHA");

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.Accepted);
        (await List()).Should().Equal("alpha");
        _lookups.Writes.Should().Be(writesAfterFirst);
    }

    [Fact(DisplayName =
        "When terms are listed, then they come back sorted ordinally, because the read model must be deterministic.")]
    public async Task list_is_sorted()
    {
        // Arrange
        await Add("zebra");
        await Add("apple");
        await Add("Mango");

        // Act
        var terms = await List();

        // Assert
        terms.Should().Equal("apple", "mango", "zebra");
    }

    [Fact(DisplayName =
        "When the list is read, then nothing is written, because a query changes no state.")]
    public async Task list_changes_nothing()
    {
        // Arrange
        await Add("alpha");
        var writes = _lookups.Writes;

        // Act
        await List();

        // Assert
        _lookups.Writes.Should().Be(writes);
    }

    [Fact(DisplayName =
        "When a term is removed, then it is gone case-insensitively and the command answers an empty 202, because commands acknowledge and the client GETs the list.")]
    public async Task remove_acknowledges_with_empty_202()
    {
        // Arrange
        await Add("alpha");
        await Add("beta");

        // Act
        var response = await Remove("ALPHA");

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.Accepted);
        (await BodyOf(response)).Should().BeEmpty();
        (await List()).Should().Equal("beta");
    }

    [Fact(DisplayName =
        "When a term that is not in the list is removed, then the answer is an empty 202 and nothing is written, because removal is idempotent.")]
    public async Task removing_a_missing_term_is_a_no_op_202()
    {
        // Arrange
        await Add("alpha");
        var writes = _lookups.Writes;

        // Act
        var response = await Remove("missing");

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.Accepted);
        (await BodyOf(response)).Should().BeEmpty();
        _lookups.Writes.Should().Be(writes);
    }

    [Fact(DisplayName =
        "When a term is added, then the command answers an empty 202 and does not return the list, because a command never returns the read model (CQRS).")]
    public async Task add_does_not_return_the_list()
    {
        // Arrange
        // Act
        var response = await Add("alpha");

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.Accepted);
        (await BodyOf(response)).Should().BeEmpty();
    }

    [Theory(DisplayName =
        "When the term is empty, whitespace, too long or contains a path separator, then add answers 400 and nothing is stored, because such a term is meaningless or cannot be removed by route.")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("a/b")]
    [InlineData("a\\b")]
    [InlineData(".")]
    [InlineData("..")]
    [InlineData("ab\tc")]
    public async Task invalid_term_is_refused_with_400(string term)
    {
        // Arrange
        // Act
        var response = await Add(term);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        _lookups.Stored.Should().BeNull();
    }

    [Theory(DisplayName =
        "When a term is shorter than 3 characters after trimming, then add answers 400 with an error and a 3-letter term is accepted, because a 1-2 letter term would remove most episodes (safety default, Jon can change the floor).")]
    [InlineData("a", false)]
    [InlineData(" ab ", false)]
    [InlineData("abc", true)]
    public async Task add_enforces_the_minimum_length(string term, bool accepted)
    {
        // Arrange
        // Act
        var response = await Add(term);

        // Assert
        response.StatusCode.Should().Be(accepted ? HttpStatusCode.Accepted : HttpStatusCode.BadRequest);
        if (!accepted)
        {
            (await BodyOf(response)).Should().Contain("error");
        }
    }

    [Fact(DisplayName =
        "When a legacy mixed-case or short term is stored, then DELETE removes it, because removal must always work and only checks the term is non-empty.")]
    public async Task delete_removes_legacy_and_short_terms()
    {
        // Arrange
        _lookups.Seed(["Legacy Term", "ab", "keep"]);

        // Act
        var first = await Remove("legacy term");
        var second = await Remove("AB");

        // Assert
        first.StatusCode.Should().Be(HttpStatusCode.Accepted);
        second.StatusCode.Should().Be(HttpStatusCode.Accepted);
        _lookups.Stored!.Terms.Should().Equal("keep");
    }

    [Fact(DisplayName =
        "When the stored list already exceeds the maximum, then re-adding an existing term is an accepted no-op and removal still works, because the cap must never block cleanup.")]
    public async Task over_cap_list_allows_readd_and_removal()
    {
        // Arrange
        _lookups.Seed(Enumerable.Range(0, global::Api.Services.EliminationTerms.EliminationTermsRules.MaxTerms + 5)
            .Select(i => $"term{i:D4}"));

        // Act
        var readd = await Add("term0001");
        var added = await Add("brand-new");
        var removed = await Remove("term0001");

        // Assert
        readd.StatusCode.Should().Be(HttpStatusCode.Accepted);
        added.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        removed.StatusCode.Should().Be(HttpStatusCode.Accepted);
        _lookups.Stored!.Terms.Should().NotContain("term0001");
    }

    [Fact(DisplayName =
        "When a unicode term is added, then it is stored lower-cased with ToLowerInvariant (CAFE-with-acute becomes cafe-with-acute and a dotless-i-sensitive I becomes i), because the repo is culture-invariant; PodcastFilter uses culture ToLower, a documented follow-up.")]
    public async Task unicode_terms_use_invariant_lower_casing()
    {
        // Arrange
        // Act
        await Add("CAF\u00C9 TITLE");
        await Add("TITLE ISLAND");

        // Assert
        _lookups.Stored!.Terms.Should().BeEquivalentTo(
            "caf\u00E9 title".ToLowerInvariant(), "title island");
        _lookups.Stored.Terms.Should().NotContain(t => t.Contains('\u0131'));
    }
    [Fact(DisplayName =
        "When the term is longer than the maximum length, then add answers 400, because the list is bounded.")]
    public async Task over_long_term_is_refused()
    {
        // Arrange
        var term = new string('a', global::Api.Services.EliminationTerms.EliminationTermsRules.MaxTermLength + 1);

        // Act
        var response = await Add(term);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact(DisplayName =
        "When the list already holds the maximum number of terms, then adding a new one answers 400 but re-adding an existing one is accepted, because the list is bounded and add stays idempotent.")]
    public async Task list_size_is_bounded()
    {
        // Arrange
        _lookups.Seed(Enumerable.Range(0, global::Api.Services.EliminationTerms.EliminationTermsRules.MaxTerms)
            .Select(i => $"term{i:D4}"));

        // Act
        var overflow = await Add("one-too-many");
        var existing = await Add("TERM0001");

        // Assert
        overflow.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        existing.StatusCode.Should().Be(HttpStatusCode.Accepted);
    }

    [Fact(DisplayName =
        "When legacy mixed-case terms are stored and any term is added, then the whole list is rewritten lower-cased and de-duplicated, because a mixed-case term never matches today.")]
    public async Task a_write_normalises_legacy_terms()
    {
        // Arrange
        _lookups.Seed(["Alpha", "ALPHA", "Beta"]);

        // Act
        await Add("gamma");

        // Assert
        _lookups.Stored!.Terms.Should().Equal("alpha", "beta", "gamma");
    }

    [Fact(DisplayName =
        "When another curator writes between this command's read and write, then the command re-reads and both terms are kept, because writes are optimistic-concurrency (ETag) guarded.")]
    public async Task concurrent_add_keeps_both_terms()
    {
        // Arrange
        _lookups.OnNextRead = () => _lookups.ExternalWrite(["alpha"]);

        // Act
        var response = await Add("beta");

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.Accepted);
        _lookups.Stored!.Terms.Should().Equal("alpha", "beta");
    }

    [Fact(DisplayName =
        "When other writers win every attempt, then the command answers 409 and keeps the other writers' terms, because the caller may safely retry.")]
    public async Task exhausted_retries_answer_409()
    {
        // Arrange
        var n = 0;
        _lookups.OnEveryRead = () => _lookups.ExternalWrite([$"other{n++}"]);

        // Act
        var response = await Add("beta");

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        _lookups.Stored!.Terms.Should().NotContain("beta");
    }

    [Theory(DisplayName =
        "When the caller lacks the curate permission (no principal, supervised-only, or a different permission), then every elimination-terms route answers 401 and the handler is not called, because the routes need curate.")]
    [InlineData(null)]
    [InlineData("curate:supervised")]
    [InlineData("supervise")]
    public async Task routes_need_curate(string? permission)
    {
        // Arrange
        var mocker = new AutoMocker();
        mocker.Use(Options.Create(new HostingOptions { TestMode = false, UserRoles = [] }));
        mocker.GetMock<IClientPrincipalFactory>()
            .Setup(f => f.CreateAsync(It.IsAny<HttpRequestData>()))
            .ReturnsAsync(permission is null
                ? null
                : new ClientPrincipal
                {
                    Claims = [new ClientPrincipalClaim { Type = "permissions", Value = permission }]
                });
        mocker.GetMock<IMemoryProbeOrchestrator>()
            .Setup(m => m.Start(It.IsAny<string>()))
            .Returns(Mock.Of<IMemoryProbeScope>());
        var sut = mocker.CreateInstance<EliminationTermsController>();

        // Act
        var get = await sut.Get(HttpTestHelpers.CreateRequestResponse("GET").Item1.Object, null!, CancellationToken.None);
        var post = await sut.Post(HttpTestHelpers.CreateRequestResponse("POST").Item1.Object, null!, new AddEliminationTermRequest { Term = "x" },
            CancellationToken.None);
        var delete = await sut.Delete(HttpTestHelpers.CreateRequestResponse("DELETE").Item1.Object, "x", null!, CancellationToken.None);

        // Assert
        get.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        post.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        delete.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        mocker.GetMock<IGetEliminationTermsHandler>().VerifyNoOtherCalls();
        mocker.GetMock<IPostEliminationTermHandler>().VerifyNoOtherCalls();
        mocker.GetMock<IDeleteEliminationTermHandler>().VerifyNoOtherCalls();
    }

    private sealed class InMemoryLookups
    {
        private string? _etag;
        private int _version;
        public Mock<ILookupRepository> Mock { get; } = new();
        public EliminationTermsDocument? Stored { get; private set; }
        public int Writes { get; private set; }
        public Action? OnNextRead { get; set; }
        public Action? OnEveryRead { get; set; }

        public InMemoryLookups()
        {
            Mock.Setup(l => l.GetEliminationTerms()).ReturnsAsync(() => Stored);
            Mock.Setup(l => l.GetEliminationTermsWithETag()).ReturnsAsync(() =>
            {
                var snapshot = Stored is null
                    ? null
                    : new EliminationTermsDocument { Terms = Stored.Terms.ToList() };
                var etag = _etag;
                var next = OnNextRead;
                OnNextRead = null;
                next?.Invoke();
                OnEveryRead?.Invoke();
                return (snapshot, etag);
            });
            Mock.Setup(l => l.TrySaveEliminationTerms(It.IsAny<EliminationTermsDocument>(), It.IsAny<string?>()))
                .ReturnsAsync((EliminationTermsDocument terms, string? etag) =>
                {
                    if (etag != _etag)
                    {
                        return false;
                    }

                    Commit(terms.Terms);
                    return true;
                });
        }

        public void Seed(IEnumerable<string> terms) => Commit(terms.ToList());

        public void ExternalWrite(IEnumerable<string> terms) => Commit(terms.ToList());

        private void Commit(List<string> terms)
        {
            Stored = new EliminationTermsDocument { Terms = terms.ToList() };
            _etag = $"v{++_version}";
            Writes++;
        }
    }

    [Fact(DisplayName =
        "Adding a term keeps the spaces of the terms already stored, because a padded term matches a whole word and " +
        "trimming it would match far more (#1983).")]
    public void adding_keeps_stored_whitespace()
    {
        // Arrange
        string[] stored = [" abc "];

        // Act
        var change = global::Api.Services.EliminationTerms.EliminationTermsRules.Add(stored, "  Word ");

        // Assert
        change.Terms.Should().BeEquivalentTo([" abc ", "word"]);
    }
}
