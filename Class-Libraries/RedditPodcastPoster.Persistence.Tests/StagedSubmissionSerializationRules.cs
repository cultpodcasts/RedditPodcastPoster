using System.Text.Json;
using FluentAssertions;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.ContentKinds;
using RedditPodcastPoster.Models.StagedSubmissions;
using RedditPodcastPoster.Persistence.Providers;

namespace RedditPodcastPoster.Persistence.Tests;

/// <summary>
/// #1678: the staged-submission document shape in Cosmos (and in CosmosDbDownloader backups) uses the shared
/// serializer options. Cosmos only honours the system property named exactly <c>ttl</c>.
/// </summary>
public class StagedSubmissionSerializationRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly JsonSerializerOptions _options = new JsonSerializerOptionsProvider().GetJsonSerializerOptions();

    private StagedSubmission CreateStagedSubmission() =>
        new()
        {
            Id = _fixture.CreateGuid(),
            SubmittedUrl = _fixture.Create<Uri>(),
            Submitter = new StagedSubmissionSubmitter
            {
                Subject = _fixture.Create<string>(),
                Permission = _fixture.Create<string>()
            },
            CreatedAt = DomainTestFixture.UtcAtTime(-(_fixture.Create<int>() % 30 + 1), TimeSpan.FromHours(10)),
            Guess = new StagedSubmissionGuess
            {
                Kind = ContentKind.Film,
                Confidence = StagedSubmissionConfidence.High,
                Alternatives = [ContentKind.TvShowEpisode]
            },
            ProposedParent = new StagedSubmissionParent
            {
                Mode = StagedSubmissionParentMode.New,
                Kind = StagedSubmissionParentKind.NewsOrganisation,
                Draft = new StagedSubmissionParentDraft { Name = _fixture.Create<string>() }
            }
        };

    [Fact(DisplayName =
        "A new staged submission defaults to state Staged with the 14-day pending ttl, and is written with type " +
        "StagedSubmission and \"ttl\" (not timeToLiveSeconds), because Cosmos TTL only activates on the system " +
        "property named ttl.")]
    public void new_item_defaults_and_writes_ttl()
    {
        // Arrange
        var item = CreateStagedSubmission();

        // Act
        var json = JsonSerializer.SerializeToNode(item, _options)!.AsObject();

        // Assert
        item.State.Should().Be(StagedSubmissionState.Staged);
        json["type"]!.GetValue<string>().Should().Be(nameof(StagedSubmission));
        json.ContainsKey("ttl").Should().BeTrue();
        json.ContainsKey("timeToLiveSeconds").Should().BeFalse();
        json["ttl"]!.GetValue<int>().Should().Be(StagedSubmissionTtl.PendingSeconds);
    }

    [Fact(DisplayName =
        "Staged-submission enums (state, source, guess kind and confidence, parent mode and kind) are written as " +
        "their names and date-times end in Z, because the Api and website read these values by name and every " +
        "stored date-time is UTC.")]
    public void enums_are_names_and_dates_are_utc()
    {
        // Arrange
        var item = CreateStagedSubmission();

        // Act
        var json = JsonSerializer.SerializeToNode(item, _options)!.AsObject();

        // Assert
        json["state"]!.GetValue<string>().Should().Be("Staged");
        json["source"]!.GetValue<string>().Should().Be("Website");
        json["guess"]!["kind"]!.GetValue<string>().Should().Be("Film");
        json["guess"]!["confidence"]!.GetValue<string>().Should().Be("High");
        json["guess"]!["alternatives"]![0]!.GetValue<string>().Should().Be("TvShowEpisode");
        json["proposedParent"]!["mode"]!.GetValue<string>().Should().Be("New");
        json["proposedParent"]!["kind"]!.GetValue<string>().Should().Be("NewsOrganisation");
        json["createdAt"]!.GetValue<string>().Should().EndWith("Z");
    }

    [Fact(DisplayName =
        "A proposed parent of kind NewsShow is written as the name \"NewsShow\" (not a number), because a " +
        "news-report submit can already attach to a news show (#1616) and the stored parent kind must include it " +
        "from the start.")]
    public void news_show_parent_kind_is_written_as_its_name()
    {
        // Arrange
        var item = CreateStagedSubmission();
        item.ProposedParent!.Kind = StagedSubmissionParentKind.NewsShow;

        // Act
        var json = JsonSerializer.SerializeToNode(item, _options)!.AsObject();
        var read = JsonSerializer.Deserialize<StagedSubmission>(json.ToJsonString(), _options)!;

        // Assert
        json["proposedParent"]!["kind"]!.GetValue<string>().Should().Be("NewsShow");
        read.ProposedParent!.Kind.Should().Be(StagedSubmissionParentKind.NewsShow);
    }

    [Fact(DisplayName =
        "A staged submission round-trips through the Cosmos serializer options with its ids, state, guess and " +
        "proposed parent intact, because the commit reads back exactly what stage wrote.")]
    public void round_trips()
    {
        // Arrange
        var item = CreateStagedSubmission();
        item.State = StagedSubmissionState.AwaitingSupervisorReview;
        item.Commit = new StagedSubmissionCommit
        {
            Kind = ContentKind.NewsReport,
            ParentKind = StagedSubmissionParentKind.NewsOrganisation,
            ParentId = _fixture.CreateGuid(),
            ChildId = _fixture.CreateGuid(),
            ParentCreated = true
        };

        // Act
        var json = JsonSerializer.Serialize(item, _options);
        var read = JsonSerializer.Deserialize<StagedSubmission>(json, _options)!;

        // Assert
        read.Should().BeEquivalentTo(item, o => o.Excluding(x => x.ETag));
    }

    [Fact(DisplayName =
        "When a scrape has a detected language and no language or identity hold, then language is written as " +
        "{ detected } (hold omitted) and identity as { candidates: [] } with no target or query, because a " +
        "decision is only required when a hold or candidates are present and null properties are omitted.")]
    public void language_and_identity_write_empty_objects_when_no_decision_is_required()
    {
        // Arrange
        var detected = _fixture.Create<string>();
        var item = CreateStagedSubmission();
        item.Scraped.Language = new StagedSubmissionLanguage { Detected = detected };
        item.Scraped.Identity = new StagedSubmissionIdentity();

        // Act
        var json = JsonSerializer.SerializeToNode(item, _options)!.AsObject();
        var language = json["scraped"]!["language"]!.AsObject();
        var identity = json["scraped"]!["identity"]!.AsObject();

        // Assert
        language["detected"]!.GetValue<string>().Should().Be(detected);
        language.ContainsKey("hold").Should().BeFalse();
        language.ContainsKey("languageDecisionRequired").Should().BeFalse();
        identity["candidates"]!.AsArray().Should().BeEmpty();
        identity.ContainsKey("target").Should().BeFalse();
        identity.ContainsKey("query").Should().BeFalse();
        identity.ContainsKey("identityDecisionRequired").Should().BeFalse();
    }

    [Fact(DisplayName =
        "When a language hold and identity candidates are stored, then they round-trip under language.hold and " +
        "identity.candidates (with target and query), because the Add dialog answers those gates from the staged " +
        "document without a resubmit.")]
    public void language_hold_and_identity_candidates_round_trip()
    {
        // Arrange
        var item = CreateStagedSubmission();
        item.Scraped.Language = new StagedSubmissionLanguage
        {
            Detected = _fixture.Create<string>(),
            Hold = new StagedSubmissionLanguageHold
            {
                Code = _fixture.Create<string>(),
                Name = _fixture.Create<string>(),
                Signals =
                [
                    new StagedSubmissionLanguageSignal
                    {
                        Field = _fixture.Create<string>(),
                        Label = _fixture.Create<string>(),
                        Excerpt = _fixture.Create<string>(),
                        Reason = _fixture.Create<string>()
                    }
                ]
            }
        };
        item.Scraped.Identity = new StagedSubmissionIdentity
        {
            Target = "Film",
            Query = _fixture.Create<string>(),
            Candidates =
            [
                new StagedSubmissionIdentityCandidate
                {
                    Key = _fixture.Create<string>(),
                    Title = _fixture.Create<string>(),
                    Year = 1990 + _fixture.Create<int>() % 30,
                    Kind = "Film",
                    Source = "tmdb",
                    TmdbId = _fixture.Create<int>(),
                    PageUrl = _fixture.Create<Uri>(),
                    Description = _fixture.Create<string>()
                }
            ]
        };

        // Act
        var json = JsonSerializer.SerializeToNode(item, _options)!.AsObject();
        var read = JsonSerializer.Deserialize<StagedSubmission>(json.ToJsonString(), _options)!;

        // Assert
        var hold = json["scraped"]!["language"]!["hold"]!.AsObject();
        hold["code"]!.GetValue<string>().Should().Be(item.Scraped.Language.Hold!.Code);
        hold["signals"]!.AsArray().Should().ContainSingle();
        var candidate = json["scraped"]!["identity"]!["candidates"]!.AsArray().Should().ContainSingle().Which!.AsObject();
        candidate["key"]!.GetValue<string>().Should().Be(item.Scraped.Identity.Candidates[0].Key);
        json["scraped"]!["identity"]!["target"]!.GetValue<string>().Should().Be("Film");
        read.Should().BeEquivalentTo(item, o => o.Excluding(x => x.ETag));
    }

    [Fact(DisplayName =
        "A discarded staged item writes discardedBy and round-trips it, and an item that was not discarded omits it, because the actor is recorded only on a discard (#1699).")]
    public void discarded_by_is_written_only_when_set()
    {
        // Arrange
        var active = CreateStagedSubmission();
        var discarded = CreateStagedSubmission();
        discarded.DiscardedBy = _fixture.Create<string>();

        // Act
        var activeJson = JsonSerializer.SerializeToNode(active, _options)!.AsObject();
        var discardedJson = JsonSerializer.SerializeToNode(discarded, _options)!.AsObject();
        var read = discardedJson.Deserialize<StagedSubmission>(_options)!;

        // Assert
        activeJson.ContainsKey("discardedBy").Should().BeFalse();
        discardedJson["discardedBy"]!.GetValue<string>().Should().Be(discarded.DiscardedBy);
        read.DiscardedBy.Should().Be(discarded.DiscardedBy);
    }
}
