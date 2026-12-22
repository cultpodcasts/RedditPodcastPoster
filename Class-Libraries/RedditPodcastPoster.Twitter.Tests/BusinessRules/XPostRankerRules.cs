using FluentAssertions;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.ContentKinds;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Twitter.Posters;

namespace RedditPodcastPoster.Twitter.Tests.BusinessRules;

/// <summary>
/// The pure X post ranker (#1947 / #1989, docs/budgeted-x-posting.md section 3.3): strict rule order
/// hero, then curator order, then recency, with a deterministic tie-break. It only orders; it never adds, drops or
/// makes an item eligible.
/// </summary>
public class XPostRankerRules
{
    private static readonly IReadOnlySet<Guid> NoHeroes = new HashSet<Guid>();
    private static readonly IReadOnlyDictionary<Guid, int> NoOrder = new Dictionary<Guid, int>();
    private readonly DomainTestFixture _fixture = new();

    private static IReadOnlySet<Guid> Heroes(params PodcastEpisode[] items) =>
        items.Select(x => x.Episode.Id).ToHashSet();

    private static IReadOnlyDictionary<Guid, int> Order(params PodcastEpisode[] inOrder) =>
        inOrder.Select((item, index) => (item.Episode.Id, index + 1)).ToDictionary(x => x.Id, x => x.Item2);

    private PodcastEpisode Item(int hoursAgo, Guid? id = null, string? contentKind = null)
    {
        var podcast = _fixture.CreatePodcast();
        var episode = _fixture.CreateStoredEpisode(podcast, e =>
        {
            e.ReleaseUtc = DomainTestFixture.UtcToday.AddHours(-hoursAgo);
            if (id.HasValue)
            {
                e.Id = id.Value;
            }
        });
        return new PodcastEpisode(podcast, episode) { ContentKind = contentKind };
    }

    [Fact(DisplayName =
        "When an item is on the hero list, then it ranks above every non-hero, even a curator-ordered newer one, because rule 1 (hero) comes before rule 2 (curator order) (D1).")]
    public void hero_ranks_before_curator_ordered_items()
    {
        // Arrange
        var curatorFirst = Item(hoursAgo: 1);
        var hero = Item(hoursAgo: 30);

        // Act
        var ranked = XPostRanker.Rank([curatorFirst, hero], Heroes(hero), Order(curatorFirst));

        // Assert
        ranked.Should().Equal(hero, curatorFirst);
    }

    [Fact(DisplayName =
        "When items have a curator rank, then they rank ascending by that rank and above un-ordered newer items, because rule 2 (curator order) comes before rule 3 (recency) (D1).")]
    public void curator_order_ranks_before_recency()
    {
        // Arrange
        var ordered2 = Item(hoursAgo: 40);
        var ordered1 = Item(hoursAgo: 45);
        var newestUnordered = Item(hoursAgo: 1);

        // Act
        var ranked = XPostRanker.Rank([newestUnordered, ordered2, ordered1], NoHeroes, Order(ordered1, ordered2));

        // Assert
        ranked.Should().Equal(ordered1, ordered2, newestUnordered);
    }

    [Fact(DisplayName =
        "When no hero list and no curator order are supplied, then items rank newest release first, because recency is the fallback for un-ordered items and equals today's provider order (D8).")]
    public void recency_is_the_fallback_for_unordered_items()
    {
        // Arrange
        var oldest = Item(hoursAgo: 40);
        var newest = Item(hoursAgo: 2);
        var middle = Item(hoursAgo: 20);

        // Act
        var ranked = XPostRanker.Rank([oldest, newest, middle], NoHeroes, NoOrder);

        // Assert
        ranked.Should().Equal(newest, middle, oldest);
    }

    [Fact(DisplayName =
        "When items have the same release time, then the lower item id ranks first, because the final tie-break is deterministic and two runs never disagree (D8).")]
    public void equal_releases_are_broken_by_ascending_id()
    {
        // Arrange
        var ids = new[] { _fixture.CreateGuid(), _fixture.CreateGuid() }.Order().ToArray();
        var low = Item(hoursAgo: 5, id: ids[0]);
        var high = Item(hoursAgo: 5, id: ids[1]);
        high.Episode.ReleaseUtc = low.Episode.ReleaseUtc;

        // Act
        var ranked = XPostRanker.Rank([high, low], NoHeroes, NoOrder);

        // Assert
        ranked.Should().Equal(low, high);
    }

    [Fact(DisplayName =
        "When two curator-ordered items share a rank, then the newer release ranks first, because recency orders items the rule above leaves tied (D8).")]
    public void equal_curator_ranks_fall_back_to_recency()
    {
        // Arrange
        var older = Item(hoursAgo: 30);
        var newer = Item(hoursAgo: 3);
        var ranks = new Dictionary<Guid, int> { [older.Episode.Id] = 1, [newer.Episode.Id] = 1 };

        // Act
        var ranked = XPostRanker.Rank([older, newer], NoHeroes, ranks);

        // Assert
        ranked.Should().Equal(newer, older);
    }

    [Fact(DisplayName =
        "When several items are heroes, then they rank among themselves by curator order, then recency, because heroes are ordered by rules 2 to 4.")]
    public void heroes_are_ordered_among_themselves_by_the_same_rules()
    {
        // Arrange
        var heroOrdered = Item(hoursAgo: 50);
        var heroNewer = Item(hoursAgo: 2);
        var heroOlder = Item(hoursAgo: 10);
        var nonHero = Item(hoursAgo: 1);

        // Act
        var ranked = XPostRanker.Rank(
            [nonHero, heroOlder, heroNewer, heroOrdered],
            Heroes(heroOrdered, heroNewer, heroOlder),
            Order(heroOrdered));

        // Assert
        ranked.Should().Equal(heroOrdered, heroNewer, heroOlder, nonHero);
    }

    [Fact(DisplayName =
        "When the same items arrive in any order, then the ranked list is identical, because ranking depends only on the items and the inputs (deterministic).")]
    public void ranking_is_deterministic_across_input_orders()
    {
        // Arrange
        var items = Enumerable.Range(0, 8).Select(i => Item(hoursAgo: i % 3 + 1)).ToArray();
        var heroes = Heroes(items[2], items[5]);
        var order = Order(items[4], items[1]);
        var expected = XPostRanker.Rank(items, heroes, order);

        // Act
        var reversed = XPostRanker.Rank(items.Reverse(), heroes, order);
        var rotated = XPostRanker.Rank(items.Skip(3).Concat(items.Take(3)), heroes, order);

        // Assert
        reversed.Should().Equal(expected);
        rotated.Should().Equal(expected);
    }

    [Fact(DisplayName =
        "When the hero list or curator order names an item that is not eligible, then the stale entry is ignored and no item is added, because ranking never changes eligibility.")]
    public void stale_entries_are_ignored_and_never_add_items()
    {
        // Arrange
        var eligibleNewer = Item(hoursAgo: 1);
        var eligibleOlder = Item(hoursAgo: 9);
        var staleHero = Item(hoursAgo: 2);
        var staleOrdered = Item(hoursAgo: 3);

        // Act
        var ranked = XPostRanker.Rank([eligibleOlder, eligibleNewer], Heroes(staleHero), Order(staleOrdered));

        // Assert
        ranked.Should().Equal(eligibleNewer, eligibleOlder);
    }

    [Fact(DisplayName =
        "When podcast episodes and catalogue playables are ranked together, then a newer catalogue item ranks above an older podcast episode, because D5 drops the podcasts-before-catalogue rule.")]
    public void podcasts_and_catalogue_rank_together_by_recency()
    {
        // Arrange
        var podcastNew = Item(hoursAgo: 1);
        var film = Item(hoursAgo: 4, contentKind: nameof(ContentKind.Film));
        var podcastOld = Item(hoursAgo: 8);

        // Act
        var ranked = XPostRanker.Rank([podcastOld, film, podcastNew], NoHeroes, NoOrder);

        // Assert
        ranked.Should().Equal(podcastNew, film, podcastOld);
    }
}
