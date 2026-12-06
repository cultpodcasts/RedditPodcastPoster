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
}
