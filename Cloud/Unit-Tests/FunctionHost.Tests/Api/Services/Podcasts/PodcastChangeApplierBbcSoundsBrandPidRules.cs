using Api.Dtos.Extensions;
using Api.Models;
using Api.Services.Podcasts;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using System.Text.Json;
using Xunit;

namespace FunctionHost.Tests.Api.Services.Podcasts;

public class PodcastChangeApplierBbcSoundsBrandPidRules
{
    private readonly DomainTestFixture _fixture = new();
    private readonly PodcastChangeApplier _applier = new(NullLogger<PodcastChangeApplier>.Instance);

    [Fact(DisplayName =
        "Podcast PATCH bbcSoundsBrandPid stores the trimmed PID so Index enrich can fetch that brand's RSS.")]
    public void applies_trimmed_bbc_sounds_brand_pid()
    {
        // Arrange
        var brandPid = CreateBbcProgrammePid();
        var podcast = _fixture.CreatePodcast(p => p.BbcSoundsBrandPid = null);
        var request = new PodcastChangeRequest { BbcSoundsBrandPid = $"  {brandPid} " };

        // Act
        _applier.Apply(podcast, request);

        // Assert
        podcast.BbcSoundsBrandPid.Should().Be(brandPid);
        podcast.HasBbcSoundsBrand().Should().BeTrue();
    }

    [Theory(DisplayName =
        "Podcast PATCH bbcSoundsBrandPid \"\" or whitespace clears the stored brand PID.")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\t")]
    public void empty_or_whitespace_clears_bbc_sounds_brand_pid(string clearValue)
    {
        // Arrange
        var podcast = _fixture.CreatePodcast(p => p.BbcSoundsBrandPid = CreateBbcProgrammePid());
        var request = new PodcastChangeRequest { BbcSoundsBrandPid = clearValue };

        // Act
        _applier.Apply(podcast, request);

        // Assert
        podcast.BbcSoundsBrandPid.Should().BeNull();
        podcast.HasBbcSoundsBrand().Should().BeFalse();
    }

    [Fact(DisplayName =
        "Podcast PATCH omitting bbcSoundsBrandPid leaves the stored brand PID unchanged.")]
    public void omit_leaves_bbc_sounds_brand_pid()
    {
        // Arrange
        var brandPid = CreateBbcProgrammePid();
        var podcast = _fixture.CreatePodcast(p => p.BbcSoundsBrandPid = brandPid);
        var request = new PodcastChangeRequest { IndexAllEpisodes = true };

        // Act
        _applier.Apply(podcast, request);

        // Assert
        podcast.BbcSoundsBrandPid.Should().Be(brandPid);
    }

    [Fact(DisplayName =
        "GET PodcastDto includes bbcSoundsBrandPid when set, so curators can see the Sounds brand on the podcast.")]
    public void podcast_dto_includes_bbc_sounds_brand_pid()
    {
        // Arrange
        var brandPid = CreateBbcProgrammePid();
        var podcast = _fixture.CreatePodcast(p => p.BbcSoundsBrandPid = brandPid);

        // Act
        var dto = podcast.ToDto();

        // Assert
        dto.BbcSoundsBrandPid.Should().Be(brandPid);
    }

    [Fact(DisplayName =
        "PATCH bbcSoundsBrandPid wire name reaches the podcast model via ToModel so a rename or missed copy fails tests.")]
    public void bbc_sounds_brand_pid_wire_name()
    {
        // Arrange
        var brandPid = CreateBbcProgrammePid();
        var json = $$"""{"bbcSoundsBrandPid":"{{brandPid}}"}""";

        // Act
        var change = JsonSerializer.Deserialize<global::Api.Dtos.PodcastChangeRequest>(json)!.ToModel();

        // Assert
        change.BbcSoundsBrandPid.Should().Be(brandPid);
    }

    private string CreateBbcProgrammePid()
    {
        const string alphabet = "abcdefghijklmnopqrstuvwxyz0123456789";
        var chars = new char[7];
        for (var i = 0; i < chars.Length; i++)
        {
            chars[i] = alphabet[Math.Abs(_fixture.Create<int>()) % alphabet.Length];
        }

        return "m" + new string(chars);
    }
}
