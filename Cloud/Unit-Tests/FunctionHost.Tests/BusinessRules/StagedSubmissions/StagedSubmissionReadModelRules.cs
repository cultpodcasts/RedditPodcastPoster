using System.Collections.Specialized;
using System.Net;
using System.Security.Claims;
using System.Text.Json;
using Api.Configuration;
using Api.Controllers;
using Api.Dtos;
using Api.Factories;
using Azure.Diagnostics;
using FluentAssertions;
using FunctionHost.Tests.Api;
using Microsoft.Azure.Functions.Worker.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Auth0.Models;
using RedditPodcastPoster.Configuration.Options;
using RedditPodcastPoster.Models.ContentKinds;
using RedditPodcastPoster.Models.StagedSubmissions;
using RedditPodcastPoster.PodcastServices.Abstractions.Models;
using RedditPodcastPoster.UrlSubmission.Staging;
using Xunit;

namespace FunctionHost.Tests.BusinessRules.StagedSubmissions;

/// <summary>
/// The staged read model (GET StagedSubmissions/{id} and the list) exposes guess, scraped, owner and proposedParent
/// so the curator's Add dialog and pending page can use them (#1845). Query only: nothing here changes a command.
/// </summary>
public class StagedSubmissionReadModelRules
{
    private const string Submitter = "sub|9";
    private readonly AutoMocker _mocker = new();

    private StagedSubmissionsController Build(string permission, string subject)
    {
        _mocker.Use<Microsoft.Extensions.Logging.ILogger<StagedSubmissionsController>>(
            NullLogger<StagedSubmissionsController>.Instance);
        _mocker.Use(Options.Create(new HostingOptions { UserRoles = [] }));
        _mocker.Use(Options.Create(new SubmitStagingOptions { Enabled = true }));
        _mocker.Use(Options.Create(new IndexerOptions { ReleasedDaysAgo = 7 }));
        var claims = new List<ClientPrincipalClaim>
        {
            new() { Type = "permissions", Value = permission },
            new() { Type = ClaimTypes.NameIdentifier, Value = subject }
        };
        _mocker.GetMock<IClientPrincipalFactory>()
            .Setup(f => f.CreateAsync(It.IsAny<HttpRequestData>()))
            .ReturnsAsync(new ClientPrincipal { Claims = claims });
        _mocker.GetMock<IMemoryProbeOrchestrator>()
            .Setup(m => m.Start(It.IsAny<string>()))
            .Returns(Mock.Of<IMemoryProbeScope>());
        _mocker.GetMock<global::Api.Services.Discovery.IStagedDiscoveryCardReader>()
            .Setup(x => x.Read(It.IsAny<IReadOnlyCollection<RedditPodcastPoster.Models.StagedSubmissions.StagedSubmission>>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<Guid, global::Api.Dtos.StagedSubmissionDiscoveryDto>());
        return _mocker.CreateInstance<StagedSubmissionsController>();
    }

    private static StagedSubmission Bare(Guid id) => new()
    {
        Id = id,
        SubmittedUrl = new Uri("https://open.spotify.com/show/abc"),
        Submitter = new StagedSubmissionSubmitter { Subject = Submitter, Permission = "submit" },
        ETag = "\"etag-v1\""
    };

    private static StagedSubmission Full(Guid id)
    {
        var item = Bare(id);
        item.Scraped = new StagedSubmissionScrapedItem
        {
            Title = "Episode one",
            Description = "About it",
            ShowName = "The Show",
            Publisher = "A Publisher",
            Release = DateTime.UtcNow.Date,
            Duration = TimeSpan.FromMinutes(45),
            Explicit = true,
            MadeAsFilm = false,
            Image = new Uri("https://img.example/a.jpg"),
            Services = new Dictionary<string, Uri> { ["spotify"] = new Uri("https://open.spotify.com/episode/x") },
            Language = new StagedSubmissionLanguage
            {
                Detected = "fr",
                Hold = new StagedSubmissionLanguageHold
                {
                    Code = "fr",
                    Name = "French",
                    Signals = [new StagedSubmissionLanguageSignal { Field = "title", Label = "Title", Excerpt = "bonjour", Reason = "word" }]
                }
            },
            Identity = new StagedSubmissionIdentity
            {
                Target = "Film",
                Query = "Some Film",
                Candidates =
                [
                    new StagedSubmissionIdentityCandidate
                        { Key = "tmdb:1", Title = "Some Film", Kind = "Film", Description = "A film", Source = "tmdb", TmdbId = 1, Year = 1999 }
                ]
            }
        };
        item.Guess = new StagedSubmissionGuess
        {
            Kind = ContentKind.NewsReport,
            Confidence = StagedSubmissionConfidence.Medium,
            Reasons = ["unknown owner"],
            Alternatives = [ContentKind.Episode]
        };
        item.Owner = new StagedSubmissionOwner
        {
            Title = "Owner title",
            SpotifyShowId = "show1",
            ApplePodcastId = 42,
            YouTubeChannelId = "UC1"
        };
        item.ProposedParent = new StagedSubmissionParent
        {
            Mode = StagedSubmissionParentMode.New,
            Kind = StagedSubmissionParentKind.NewsOrganisation,
            Name = "New Org",
            Draft = new StagedSubmissionParentDraft { Name = "New Org", Publisher = "Pub", Language = "fr" }
        };
        return item;
    }

    private async Task<JsonDocument> Get(StagedSubmissionsController sut, Guid id, HttpStatusCode expected = HttpStatusCode.OK)
    {
        var (req, _) = HttpTestHelpers.CreateRequestResponse("GET");
        var result = await sut.GetById(req.Object, id, req.Object.FunctionContext, CancellationToken.None);
        result.StatusCode.Should().Be(expected);
        return await Body(result);
    }

    private static async Task<JsonDocument> Body(HttpResponseData result)
    {
        result.Body.Position = 0;
        using var reader = new StreamReader(result.Body, leaveOpen: true);
        var text = await reader.ReadToEndAsync();
        return JsonDocument.Parse(string.IsNullOrWhiteSpace(text) ? "{}" : text);
    }

    private void StoreForGet(StagedSubmission item) =>
        _mocker.GetMock<IStagedSubmissionService>()
            .Setup(s => s.Get(item.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(item);

    [Fact(DisplayName =
        "A staged item's stored guess is on the read model as guess { kind, confidence, reasons } with string enums and camelCase names, because the Add dialog preselects the kind from it.")]
    public async Task guess_is_exposed()
    {
        // Arrange
        var item = Full(Guid.NewGuid());
        StoreForGet(item);
        var sut = Build("curate", "cur|1");

        // Act
        using var doc = await Get(sut, item.Id);

        // Assert
        var guess = doc.RootElement.GetProperty("guess");
        guess.GetProperty("kind").GetString().Should().Be("NewsReport");
        guess.GetProperty("confidence").GetString().Should().Be("Medium");
        guess.GetProperty("reasons").EnumerateArray().Select(r => r.GetString()).Should().Equal("unknown owner");
        guess.EnumerateObject().Select(p => p.Name).Should().Equal("kind", "confidence", "reasons");
    }

    [Fact(DisplayName =
        "A guess with no reasons omits reasons from the wire rather than writing an empty array.")]
    public async Task guess_without_reasons_omits_reasons()
    {
        // Arrange
        var item = Bare(Guid.NewGuid());
        item.Guess = new StagedSubmissionGuess { Kind = ContentKind.Film, Confidence = StagedSubmissionConfidence.High };
        StoreForGet(item);
        var sut = Build("curate", "cur|1");

        // Act
        using var doc = await Get(sut, item.Id);

        // Assert
        doc.RootElement.GetProperty("guess").TryGetProperty("reasons", out _).Should().BeFalse();
    }

    [Fact(DisplayName =
        "A staged item's server-derived owner is on the read model as owner { title, spotifyShowId, applePodcastId, youTubeChannelId }, so the Add dialog can show the owner line and prefill a new parent.")]
    public async Task owner_is_exposed()
    {
        // Arrange
        var item = Full(Guid.NewGuid());
        StoreForGet(item);
        var sut = Build("curate", "cur|1");

        // Act
        using var doc = await Get(sut, item.Id);

        // Assert
        var owner = doc.RootElement.GetProperty("owner");
        owner.GetProperty("title").GetString().Should().Be("Owner title");
        owner.GetProperty("spotifyShowId").GetString().Should().Be("show1");
        owner.GetProperty("applePodcastId").GetInt64().Should().Be(42);
        owner.GetProperty("youTubeChannelId").GetString().Should().Be("UC1");
    }

    [Fact(DisplayName =
        "Owner ids that are not set are omitted from owner on the wire (WhenWritingNull), so a Spotify-only owner has no applePodcastId or youTubeChannelId.")]
    public async Task owner_omits_unset_ids()
    {
        // Arrange
        var item = Bare(Guid.NewGuid());
        item.Owner = new StagedSubmissionOwner { SpotifyShowId = "show1" };
        StoreForGet(item);
        var sut = Build("curate", "cur|1");

        // Act
        using var doc = await Get(sut, item.Id);

        // Assert
        doc.RootElement.GetProperty("owner").EnumerateObject().Select(p => p.Name).Should().Equal("spotifyShowId");
    }

    [Fact(DisplayName =
        "A staged item's proposed parent is on the read model as proposedParent { mode, kind, id?, name, draft?, candidateIds? } with string enums, and the fields of a mode that does not use them are omitted.")]
    public async Task proposed_parent_is_exposed()
    {
        // Arrange
        var item = Full(Guid.NewGuid());
        StoreForGet(item);
        var sut = Build("curate", "cur|1");

        // Act
        using var doc = await Get(sut, item.Id);

        // Assert
        var parent = doc.RootElement.GetProperty("proposedParent");
        parent.GetProperty("mode").GetString().Should().Be("New");
        parent.GetProperty("kind").GetString().Should().Be("NewsOrganisation");
        parent.GetProperty("name").GetString().Should().Be("New Org");
        parent.GetProperty("draft").GetProperty("publisher").GetString().Should().Be("Pub");
        parent.TryGetProperty("id", out _).Should().BeFalse();
        parent.TryGetProperty("candidateIds", out _).Should().BeFalse();
    }

    [Fact(DisplayName =
        "An ambiguous proposed parent carries candidateIds, so the Add dialog can offer the candidates.")]
    public async Task ambiguous_parent_exposes_candidate_ids()
    {
        // Arrange
        var candidate = Guid.NewGuid();
        var item = Bare(Guid.NewGuid());
        item.ProposedParent = new StagedSubmissionParent
        {
            Mode = StagedSubmissionParentMode.Ambiguous,
            Kind = StagedSubmissionParentKind.Podcast,
            CandidateIds = [candidate]
        };
        StoreForGet(item);
        var sut = Build("curate", "cur|1");

        // Act
        using var doc = await Get(sut, item.Id);

        // Assert
        doc.RootElement.GetProperty("proposedParent").GetProperty("candidateIds").EnumerateArray()
            .Select(c => c.GetGuid()).Should().Equal(candidate);
    }

    [Fact(DisplayName =
        "The scraped summary is on the read model: title, description, showName, publisher, release (UTC Z), duration, explicit, madeAsFilm, image, services and the language and identity prompts, because the Add dialog header, forms and inline prompts are built from it.")]
    public async Task scraped_summary_is_exposed()
    {
        // Arrange
        var item = Full(Guid.NewGuid());
        StoreForGet(item);
        var sut = Build("curate", "cur|1");

        // Act
        using var doc = await Get(sut, item.Id);

        // Assert
        var scraped = doc.RootElement.GetProperty("scraped");
        scraped.GetProperty("title").GetString().Should().Be("Episode one");
        scraped.GetProperty("showName").GetString().Should().Be("The Show");
        scraped.GetProperty("description").GetString().Should().Be("About it");
        scraped.GetProperty("publisher").GetString().Should().Be("A Publisher");
        scraped.GetProperty("madeAsFilm").GetBoolean().Should().BeFalse();
        scraped.GetProperty("language").GetProperty("hold").GetProperty("code").GetString().Should().Be("fr");
        scraped.GetProperty("language").GetProperty("hold").GetProperty("name").GetString().Should().Be("French");
        scraped.GetProperty("identity").GetProperty("candidates")[0].GetProperty("description").GetString()
            .Should().Be("A film");
        scraped.GetProperty("release").GetString().Should().EndWith("Z");
        scraped.GetProperty("duration").GetString().Should().Be("00:45:00");
        scraped.GetProperty("explicit").GetBoolean().Should().BeTrue();
        scraped.GetProperty("image").GetString().Should().Be("https://img.example/a.jpg");
        scraped.GetProperty("services").GetProperty("spotify").GetString()
            .Should().Be("https://open.spotify.com/episode/x");
        scraped.GetProperty("language").GetProperty("detected").GetString().Should().Be("fr");
        scraped.GetProperty("language").GetProperty("hold").GetProperty("signals")[0].GetProperty("excerpt")
            .GetString().Should().Be("bonjour");
        scraped.GetProperty("identity").GetProperty("candidates")[0].GetProperty("key").GetString()
            .Should().Be("tmdb:1");
    }

    [Fact(DisplayName =
        "Unset scraped fields are omitted from scraped on the wire (WhenWritingNull) and services is always an object, so a client can rely on it.")]
    public async Task scraped_omits_unset_fields()
    {
        // Arrange
        var item = Bare(Guid.NewGuid());
        item.Scraped = new StagedSubmissionScrapedItem { Title = "Only a title" };
        StoreForGet(item);
        var sut = Build("curate", "cur|1");

        // Act
        using var doc = await Get(sut, item.Id);

        // Assert
        doc.RootElement.GetProperty("scraped").EnumerateObject().Select(p => p.Name)
            .Should().Equal("title", "services");
    }

    [Fact(DisplayName =
        "A staged item with no guess, owner or proposed parent omits all three from the wire (WhenWritingNull), not null, so a flag-era item reads unchanged.")]
    public async Task absent_fields_are_omitted()
    {
        // Arrange
        var item = Bare(Guid.NewGuid());
        StoreForGet(item);
        var sut = Build("curate", "cur|1");

        // Act
        using var doc = await Get(sut, item.Id);

        // Assert
        foreach (var name in new[] { "guess", "owner", "proposedParent" })
        {
            doc.RootElement.TryGetProperty(name, out _).Should().BeFalse(name);
        }
    }

    [Fact(DisplayName =
        "Every item in the staged list carries guess, scraped, owner and proposedParent, so the pending page needs no per-item GET.")]
    public async Task list_items_carry_the_new_fields()
    {
        // Arrange
        var item = Full(Guid.NewGuid());
        _mocker.GetMock<IStagedSubmissionService>()
            .Setup(s => s.List(It.IsAny<StagedSubmissionState?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<StagedSubmission> { item });
        var sut = Build("curate", "cur|1");
        var (req, _) = HttpTestHelpers.CreateRequestResponse("GET");
        req.Setup(r => r.Query).Returns(new NameValueCollection());

        // Act
        var result = await sut.List(req.Object, req.Object.FunctionContext, CancellationToken.None);

        // Assert
        using var doc = await Body(result);
        var first = doc.RootElement[0];
        first.GetProperty("guess").GetProperty("kind").GetString().Should().Be("NewsReport");
        first.GetProperty("scraped").GetProperty("title").GetString().Should().Be("Episode one");
        first.GetProperty("owner").GetProperty("spotifyShowId").GetString().Should().Be("show1");
        first.GetProperty("proposedParent").GetProperty("mode").GetString().Should().Be("New");
    }

    [Fact(DisplayName =
        "List items omit scraped.description (the full text is several KB each) while the single GET keeps it, so the unpaged list stays small.")]
    public async Task list_omits_scraped_description_but_get_keeps_it()
    {
        // Arrange
        var item = Full(Guid.NewGuid());
        StoreForGet(item);
        _mocker.GetMock<IStagedSubmissionService>()
            .Setup(s => s.List(It.IsAny<StagedSubmissionState?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<StagedSubmission> { item });
        var sut = Build("curate", "cur|1");
        var (req, _) = HttpTestHelpers.CreateRequestResponse("GET");
        req.Setup(r => r.Query).Returns(new NameValueCollection());

        // Act
        var listed = await sut.List(req.Object, req.Object.FunctionContext, CancellationToken.None);
        using var list = await Body(listed);
        using var single = await Get(sut, item.Id);

        // Assert
        list.RootElement[0].GetProperty("scraped").TryGetProperty("description", out _).Should().BeFalse();
        list.RootElement[0].GetProperty("scraped").GetProperty("title").GetString().Should().Be("Episode one");
        single.RootElement.GetProperty("scraped").GetProperty("description").GetString().Should().Be("About it");
    }

    [Fact(DisplayName =
        "A stored item with explicit-null scraped, services, hold signals or identity candidates still maps (empty collections), so one bad document cannot 500 the whole list.")]
    public async Task explicit_null_collections_do_not_throw()
    {
        // Arrange
        var item = Full(Guid.NewGuid());
        item.Scraped.Services = null!;
        item.Scraped.Language!.Hold!.Signals = null!;
        item.Scraped.Identity!.Candidates = null!;
        var nullScraped = Bare(Guid.NewGuid());
        nullScraped.Scraped = null!;

        // Act
        var dto = StagedSubmissionDto.From(item);
        var bare = StagedSubmissionDto.From(nullScraped);

        // Assert
        dto.Scraped.Services.Should().BeEmpty();
        dto.Scraped.Language!.Hold!.Signals.Should().BeEmpty();
        dto.Scraped.Identity!.Candidates.Should().BeEmpty();
        bare.Scraped.Services.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "A submit-only caller reads the new fields on their own item, so a submitter sees what they staged.")]
    public async Task submit_only_caller_reads_new_fields_on_own_item()
    {
        // Arrange
        var item = Full(Guid.NewGuid());
        StoreForGet(item);
        var sut = Build("submit", Submitter);

        // Act
        using var own = await Get(sut, item.Id);

        // Assert
        own.RootElement.GetProperty("guess").GetProperty("kind").GetString().Should().Be("NewsReport");
    }

    [Fact(DisplayName =
        "A submit-only caller still gets 404 with none of the new fields on another subject's item, so the read model adds no visibility.")]
    public async Task submit_only_caller_still_gets_404_on_another_subjects_item()
    {
        // Arrange
        var item = Full(Guid.NewGuid());
        StoreForGet(item);
        var sut = Build("submit", "sub|other");

        // Act
        using var foreign = await Get(sut, item.Id, HttpStatusCode.NotFound);

        // Assert
        foreign.RootElement.TryGetProperty("guess", out _).Should().BeFalse();
        foreign.RootElement.TryGetProperty("scraped", out _).Should().BeFalse();
    }

    [Fact(DisplayName =
        "The read model leaks no internal fields: not the raw submitter object, its supervised flag, supervisor subjects, decision, commit, discardedBy, ttl, discoveryResultId, or guess alternatives, so internals stay server-side.")]
    public async Task internal_fields_do_not_leak()
    {
        // Arrange
        var item = Full(Guid.NewGuid());
        item.Submitter.SupervisorSubjects = ["sup|1"];
        item.DiscoveryResultId = Guid.NewGuid();
        item.DiscardedBy = "cur|1";
        item.Decision = new StagedSubmissionDecision();
        item.Commit = new StagedSubmissionCommit();
        StoreForGet(item);
        var sut = Build("curate", "cur|1");

        // Act
        var (req, _) = HttpTestHelpers.CreateRequestResponse("GET");
        var result = await sut.GetById(req.Object, item.Id, req.Object.FunctionContext, CancellationToken.None);
        result.Body.Position = 0;
        var raw = await new StreamReader(result.Body).ReadToEndAsync();

        // Assert
        foreach (var forbidden in new[]
                 {
                     "submitter", "supervised", "sup|1", "supervisorSubjects", "decision", "commit", "discardedBy",
                     "discoveryResultId", "ttl", "_etag", "alternatives", "modelType"
                 })
        {
            raw.Should().NotContain($"\"{forbidden}\"", forbidden);
        }

        raw.Should().NotContain("sup|1");
    }

    [Fact(DisplayName =
        "The new read-model properties are wire-named guess, scraped, owner and proposedParent (camelCase), pinned on StagedSubmissionDto.")]
    public void wire_names_are_pinned()
    {
        // Arrange
        var names = typeof(StagedSubmissionDto).GetProperties()
            .Select(p => (p.Name, Wire: ((System.Text.Json.Serialization.JsonPropertyNameAttribute?)Attribute
                .GetCustomAttribute(p, typeof(System.Text.Json.Serialization.JsonPropertyNameAttribute)))?.Name))
            .ToDictionary(x => x.Name, x => x.Wire);

        // Assert
        names["Guess"].Should().Be("guess");
        names["Scraped"].Should().Be("scraped");
        names["Owner"].Should().Be("owner");
        names["ProposedParent"].Should().Be("proposedParent");
    }
}
