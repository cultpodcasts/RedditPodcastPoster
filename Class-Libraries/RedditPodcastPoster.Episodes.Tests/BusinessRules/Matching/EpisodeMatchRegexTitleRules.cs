using System.Text.RegularExpressions;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using RedditPodcastPoster.EpisodeLookup.Extensions;
using RedditPodcastPoster.Episodes.Extensions;
using RedditPodcastPoster.Episodes.Matching;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Episodes;

namespace RedditPodcastPoster.Episodes.Tests.BusinessRules.Matching;

public class EpisodeMatchRegexTitleRules
{
    private readonly DomainTestFixture _fixture = new();

    [Fact(DisplayName =
        "When the podcast's episode match regex captures a title from both episodes and the two differ only in case, " +
        "they are the same episode outright, without release or duration evidence (#1888).")]
    public void a_case_only_difference_in_the_title_group_is_certain()
    {
        // Arrange
        var services = new ServiceCollection();
        services.AddEpisodesDomain().AddEpisodeLookup();
        using var provider = services.BuildServiceProvider();
        var podcast = _fixture.CreatePodcast();
        var title = "Bonus Episode " + new string(_fixture.CreateTitle().Where(char.IsLetter).ToArray());
        var stored = _fixture.CreateStoredEpisode(podcast, e => e.Title = title);
        var incoming = _fixture.CreateStoredEpisode(podcast, e =>
        {
            e.Title = title.ToUpperInvariant();
            e.ReleaseUtc = stored.ReleaseUtc.AddYears(-1);
            e.Length = stored.Length * 3;
        });

        // Act
        var kind = provider.GetRequiredService<IEpisodePlatformMatcher>().Classify(
            stored, incoming, new Regex("^(?<title>.+)$"), podcast, [stored]);

        // Assert
        kind.Should().Be(EpisodeMatchKind.Certain);
    }
}
