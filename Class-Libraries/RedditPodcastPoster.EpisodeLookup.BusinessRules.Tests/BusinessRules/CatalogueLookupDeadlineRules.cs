using FluentAssertions;
using RedditPodcastPoster.Episodes.Matching;
using RedditPodcastPoster.Episodes.Matching.Candidates;
using RedditPodcastPoster.Episodes.TestSupport;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.Podcasts;
using Microsoft.Extensions.Logging;

namespace RedditPodcastPoster.EpisodeLookup.BusinessRules.Tests.BusinessRules;

/// <summary>
/// #1865: a submit took ~23 s because one service lookup had no deadline. Every <c>FindMatch</c> now runs under
/// <see cref="EpisodeLookupOptions.LookupDeadline"/>; when it is spent the lookup degrades to "no match from this
/// service" (never an exception) so the submit carries on with the other services.
/// </summary>
public class CatalogueLookupDeadlineRules
{
    private static readonly DateTime Now = DomainTestFixture.UtcDateDaysAgo(0).AddHours(12);
    private const string Title = "Lantern Harbour Night Stories With A Guest From The Archive";

    public sealed record Item(string Id, string Title, DateTime Release);

    /// <summary>One-page show whose page read blocks until cancelled when <paramref name="hang"/> is set.</summary>
    private sealed class Source(string platform, bool hang, Item? hit = null) : ICatalogueCandidateSource<Item>
    {
        public int PageCalls { get; private set; }
        public string Platform => platform;
        public string? ShowId => "show";
        public Task<int?> ProbeShowEpisodeCount(CancellationToken cancellationToken) => Task.FromResult<int?>(1);

        public async Task<CatalogueShowPage<Item>?> GetNewestPage(int pageIndex, CancellationToken cancellationToken)
        {
            PageCalls++;
            if (hang)
            {
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }

            return new CatalogueShowPage<Item>(hit == null ? [] : [hit], false);
        }

        public Task<IReadOnlyList<Item>> SearchByTitle(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<Item>>([]);

        public string GetId(Item item) => item.Id;

        public Episode ToCatalogueEpisode(Item item) =>
            new() { Title = item.Title, Length = TimeSpan.FromMinutes(44), ReleaseUtc = item.Release };
    }

    private static CatalogueLookup Lookup() =>
        new("Podcast", Title, Now.Date.AddDays(-1), TimeSpan.FromMinutes(44), Service.YouTube)
        {
            Flow = EpisodeLookupFlow.Submit,
            ShowEpisodeCount = 1
        };

    private static CatalogueLookupExecutor Sut(TimeSpan? deadline, RecordingLogger<CatalogueLookupExecutor> logger) =>
        CatalogueTestServices.CreateExecutor(
            timeProvider: new FixedTimeProvider(Now),
            options: deadline is { } d ? new EpisodeLookupOptions { LookupDeadline = d } : new EpisodeLookupOptions(),
            logger: logger);

    [Fact(DisplayName =
        "RULE (#1865): a service lookup that outlives LookupDeadline degrades to no match (stage 'deadline-exceeded', no exception) and logs a Warning with the stable prefix.")]
    public async Task Deadline_exceeded_degrades_to_no_match_and_logs()
    {
        // Arrange
        var logger = new RecordingLogger<CatalogueLookupExecutor>();
        var source = new Source(CataloguePlatforms.Spotify, hang: true);

        // Act
        var result = await Sut(TimeSpan.FromMilliseconds(100), logger).FindMatch(Lookup(), source);

        // Assert
        result.Match.Should().BeNull();
        result.Stage.Should().Be(CatalogueLookupExecutor.StageDeadlineExceeded);
        logger.Entries.Should().ContainSingle(e =>
            e.Level == LogLevel.Warning &&
            e.Message.StartsWith(CatalogueLookupExecutor.DeadlineLogMessagePrefix) &&
            e.Message.Contains("platform='Spotify'"));
    }

    [Fact(DisplayName =
        "RULE (#1865): a lookup that finishes inside the deadline returns exactly what it did before and logs no deadline warning.")]
    public async Task Within_deadline_is_unchanged()
    {
        // Arrange
        var logger = new RecordingLogger<CatalogueLookupExecutor>();
        var hit = new Item("id0", Title, Now.Date.AddDays(-1));
        var source = new Source(CataloguePlatforms.Spotify, hang: false, hit);

        // Act
        var result = await Sut(null, logger).FindMatch(Lookup(), source);

        // Assert
        result.Match.Should().BeSameAs(hit);
        result.Stage.Should().NotBe(CatalogueLookupExecutor.StageDeadlineExceeded);
        logger.Entries.Should().NotContain(e => e.Message.StartsWith(CatalogueLookupExecutor.DeadlineLogMessagePrefix));
    }

    [Fact(DisplayName =
        "RULE (#1865): one service hitting its deadline does not stop the next service lookup, which gets its own full deadline and matches.")]
    public async Task Other_services_are_still_consulted()
    {
        // Arrange
        var logger = new RecordingLogger<CatalogueLookupExecutor>();
        var sut = Sut(TimeSpan.FromMilliseconds(100), logger);
        var hit = new Item("a0", Title, Now.Date.AddDays(-1));
        var spotify = new Source(CataloguePlatforms.Spotify, hang: true);
        var apple = new Source(CataloguePlatforms.Apple, hang: false, hit);

        // Act
        var spotifyResult = await sut.FindMatch(Lookup(), spotify);
        var appleResult = await sut.FindMatch(Lookup(), apple);

        // Assert
        spotifyResult.Stage.Should().Be(CatalogueLookupExecutor.StageDeadlineExceeded);
        appleResult.Match.Should().BeSameAs(hit);
    }

    [Fact(DisplayName =
        "RULE (#1865): cancellation requested by the caller is not a deadline: it still propagates as OperationCanceledException.")]
    public async Task Caller_cancellation_still_propagates()
    {
        // Arrange
        var logger = new RecordingLogger<CatalogueLookupExecutor>();
        var source = new Source(CataloguePlatforms.Spotify, hang: true);
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        // Act
        var act = () => Sut(null, logger).FindMatch(Lookup(), source, cancellationToken: cts.Token);

        // Assert
        await act.Should().ThrowAsync<OperationCanceledException>();
        logger.Entries.Should().NotContain(e => e.Message.StartsWith(CatalogueLookupExecutor.DeadlineLogMessagePrefix));
    }

    [Fact(DisplayName =
        "RULE (#1865): the lookup deadline defaults to 30 seconds and is rejected outside 1 to 300 seconds.")]
    public void Deadline_default_and_validation()
    {
        // Arrange
        var defaults = new EpisodeLookupOptions();

        // Act
        var tooSmall = new EpisodeLookupOptions { LookupDeadline = TimeSpan.Zero };
        var tooLarge = new EpisodeLookupOptions { LookupDeadline = TimeSpan.FromSeconds(301) };

        // Assert
        defaults.LookupDeadline.Should().Be(TimeSpan.FromSeconds(30));
        EpisodeLookupOptions.IsValid(defaults).Should().BeTrue();
        EpisodeLookupOptions.IsValid(tooSmall).Should().BeFalse();
        EpisodeLookupOptions.IsValid(tooLarge).Should().BeFalse();
    }
}
