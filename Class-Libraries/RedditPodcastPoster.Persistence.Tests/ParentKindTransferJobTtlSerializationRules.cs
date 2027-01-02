using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Persistence.Providers;

namespace RedditPodcastPoster.Persistence.Tests;

/// <summary>
/// Cosmos activates item TTL only on the JSON system property named exactly <c>ttl</c>. CamelCase naming alone
/// would emit <c>timeToLiveSeconds</c>, which does not expire the job.
/// </summary>
public class ParentKindTransferJobTtlSerializationRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly JsonSerializerOptions _options = new JsonSerializerOptionsProvider().GetJsonSerializerOptions();

    [Fact(DisplayName =
        "A new kind-transfer job defaults to the 7-day ttl and Cosmos STJ options write it as \"ttl\" (not " +
        "timeToLiveSeconds) and round-trip it, because Cosmos TTL only activates on the system property named ttl.")]
    public void job_ttl_defaults_writes_as_ttl_and_round_trips()
    {
        // Arrange
        var job = new ParentKindTransferJob
        {
            PodcastId = _fixture.CreateGuid(),
            Phase = ParentKindTransferJobPhase.Completed
        };

        // Act
        var json = JsonSerializer.SerializeToNode(job, _options)!.AsObject();
        var read = json.Deserialize<ParentKindTransferJob>(_options)!;

        // Assert
        job.TimeToLiveSeconds.Should().Be(ParentKindTransferJob.DefaultTimeToLiveSeconds);
        json.ContainsKey("ttl").Should().BeTrue();
        json.ContainsKey("timeToLiveSeconds").Should().BeFalse();
        json["ttl"]!.GetValue<int>().Should().Be(ParentKindTransferJob.DefaultTimeToLiveSeconds);
        read.TimeToLiveSeconds.Should().Be(ParentKindTransferJob.DefaultTimeToLiveSeconds);
    }

    [Fact(DisplayName =
        "A job's copy-verified time survives serialisation under \"copyVerifiedUtc\", and an unverified job writes " +
        "no such property, because reads choose the container by it (ADR 0008).")]
    public void job_copy_verified_time_round_trips()
    {
        // Arrange
        var verified = new ParentKindTransferJob
        {
            PodcastId = _fixture.CreateGuid(),
            CopyVerifiedUtc = DateTime.UtcNow
        };
        var unverified = new ParentKindTransferJob { PodcastId = _fixture.CreateGuid() };

        // Act
        var json = JsonSerializer.SerializeToNode(verified, _options)!.AsObject();
        var read = json.Deserialize<ParentKindTransferJob>(_options)!;
        var unverifiedJson = JsonSerializer.SerializeToNode(unverified, _options)!.AsObject();

        // Assert
        json.ContainsKey("copyVerifiedUtc").Should().BeTrue();
        read.CopyVerifiedUtc.Should().Be(verified.CopyVerifiedUtc);
        unverifiedJson.ContainsKey("copyVerifiedUtc").Should().BeFalse();
    }

    [Fact(DisplayName =
        "A job document written before the ttl existed (no \"ttl\" in the JSON) deserialises, keeps its file key, " +
        "and gains the default ttl in memory, so re-saving it makes it expire like any new job.")]
    public void legacy_job_without_ttl_deserialises_with_default()
    {
        // Arrange
        var legacy = new ParentKindTransferJob
        {
            PodcastId = _fixture.CreateGuid(),
            Phase = ParentKindTransferJobPhase.Failed
        };
        var json = JsonSerializer.SerializeToNode(legacy, _options)!.AsObject();
        json.Remove("ttl");

        // Act
        var read = json.Deserialize<ParentKindTransferJob>(_options)!;

        // Assert
        read.PodcastId.Should().Be(legacy.PodcastId);
        read.Phase.Should().Be(ParentKindTransferJobPhase.Failed);
        read.FileKey.Should().Be(nameof(ParentKindTransferJob));
        read.TimeToLiveSeconds.Should().Be(ParentKindTransferJob.DefaultTimeToLiveSeconds);
    }
}
