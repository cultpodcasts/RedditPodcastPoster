using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using RedditPodcastPoster.Cloudflare.Clients;
using RedditPodcastPoster.Cloudflare.Models;
using RedditPodcastPoster.CloudflareRedirect.Configuration;
using RedditPodcastPoster.CloudflareRedirect.Models;
using RedditPodcastPoster.CloudflareRedirect.Services;
using Xunit;

namespace FunctionHost.Tests.Redirects;

public class CatalogueRedirectRules
{
    private const string Namespace = "synthetic-redirect-namespace";
    private readonly Mock<IKVClient> _kv = new();
    private readonly Dictionary<string, string> _existing = [];
    private readonly List<KVRecord> _writes = [];

    public CatalogueRedirectRules()
    {
        _kv.Setup(k => k.GetAll(Namespace)).ReturnsAsync(() => _existing);
        _kv.Setup(k => k.Write(It.IsAny<KVRecord>(), Namespace))
            .Callback<KVRecord, string>((record, _) =>
            {
                _writes.Add(record);
                _existing[record.Key] = record.Value;
            })
            .ReturnsAsync(new WriteResult(true));
        _kv.Setup(k => k.Write(It.IsAny<IEnumerable<KVRecord>>(), Namespace))
            .Callback<IEnumerable<KVRecord>, string>((records, _) =>
            {
                foreach (var record in records)
                {
                    _bulkWrites.Add(record);
                    _existing[record.Key] = record.Value;
                }
            })
            .ReturnsAsync(() => new WriteResult(_bulkWriteSucceeds));
    }

    private readonly List<KVRecord> _bulkWrites = [];
    private bool _bulkWriteSucceeds = true;

    /// <summary>The website's one-hop read (kv-redirect.ts): the KV value for /tv/{name}[/{id}] as a news path, or null.</summary>
    private string? WebsiteTarget(string name, string? itemId)
    {
        if (!_existing.TryGetValue($"tv/{name}", out var value))
        {
            return null;
        }

        var match = System.Text.RegularExpressions.Regex.Match(value, @"^news/([^/]+)/([^/]+)$");
        return match.Success ? $"/news/{match.Groups[1].Value}/{match.Groups[2].Value}{(itemId is null ? "" : "/" + itemId)}" : null;
    }

    private RedirectService Service => new(
        _kv.Object,
        Options.Create(new RedirectOptions { KVRedirectNamespaceId = Namespace }),
        NullLogger<RedirectService>.Instance);

    [Theory(DisplayName =
        "A catalogue redirect is written to the podcast redirect KV namespace as '{route root}/{old}' -> '{new}', " +
        "so the website can look it up from the path, and it never collides with a podcast key (which has no '/').")]
    [InlineData(CatalogueRedirectKind.NewsOrganisation, "news/Synthetic Old")]
    [InlineData(CatalogueRedirectKind.TvShow, "tv/Synthetic Old")]
    [InlineData(CatalogueRedirectKind.Film, "film/Synthetic Old")]
    [InlineData(CatalogueRedirectKind.NewsShow, "newsshow/Synthetic Old")]
    public async Task writes_prefixed_key(CatalogueRedirectKind kind, string key)
    {
        // Act
        var created = await Service.CreateCatalogueRedirect(new CatalogueRedirect(kind, "Synthetic Old", "Synthetic New"));

        // Assert
        created.Should().BeTrue();
        _writes.Should().ContainSingle();
        _writes[0].Key.Should().Be(key);
        _writes[0].Value.Should().Be("Synthetic New");
    }

    [Fact(DisplayName =
        "Like the podcast loop guard, a redirect is refused (nothing written) when one of the same kind already starts at the new name, in any case.")]
    public async Task refuses_loop()
    {
        // Arrange
        _existing["tv/synthetic new"] = "Synthetic Old";

        // Act
        var created = await Service.CreateCatalogueRedirect(
            new CatalogueRedirect(CatalogueRedirectKind.TvShow, "Synthetic Old", "Synthetic New"));

        // Assert
        created.Should().BeFalse();
        _writes.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "A news show redirect is refused (nothing written) when newsshow/{new} is already a redirect source, in any case, " +
        "so renaming a show back to a name it was redirected away from needs the stale key removed first.")]
    public async Task news_show_refuses_loop()
    {
        // Arrange
        _existing["newsshow/synthetic old"] = "Synthetic New";

        // Act
        var created = await Service.CreateCatalogueRedirect(
            new CatalogueRedirect(CatalogueRedirectKind.NewsShow, "Synthetic New", "Synthetic Old"));

        // Assert
        created.Should().BeFalse();
        _writes.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "Redirects of other kinds, including a podcast redirect from the same name, do not block a catalogue redirect.")]
    public async Task other_kinds_do_not_block()
    {
        // Arrange
        _existing["Synthetic New"] = "Synthetic Podcast";
        _existing["news/Synthetic New"] = "Synthetic Org";

        // Act
        var created = await Service.CreateCatalogueRedirect(
            new CatalogueRedirect(CatalogueRedirectKind.TvShow, "Synthetic Old", "Synthetic New"));

        // Assert
        created.Should().BeTrue();
        _writes.Single().Key.Should().Be("tv/Synthetic Old");
    }

    [Fact(DisplayName =
        "Writing the same redirect again (a retried rename) is allowed and idempotent; a failed KV write throws so the rename fails before anything is saved.")]
    public async Task retry_and_write_failure()
    {
        // Arrange
        _existing["film/Synthetic Old"] = "Synthetic New";

        // Act
        var again = await Service.CreateCatalogueRedirect(
            new CatalogueRedirect(CatalogueRedirectKind.Film, "Synthetic Old", "Synthetic New"));
        _kv.Setup(k => k.Write(It.IsAny<KVRecord>(), Namespace)).ReturnsAsync(new WriteResult(false));
        var failing = () => Service.CreateCatalogueRedirect(
            new CatalogueRedirect(CatalogueRedirectKind.Film, "Synthetic Old", "Synthetic New"));

        // Assert
        again.Should().BeTrue();
        await failing.Should().ThrowAsync<InvalidOperationException>();
    }

    [Fact(DisplayName =
        "Website contract (kv-redirect.spec.ts, RPP #1770): a TV show moved to a news show is written as KV key 'tv/{old TV show name}' -> value 'news/{organisation}/{news show}' with raw display names " +
        "(the website's fixture 'tv/bbc-panorama' -> 'news/BBC News/Panorama'), never a bare name and never percent-encoded.")]
    public async Task tv_show_to_news_show_writes_the_value_the_website_reads()
    {
        // Arrange
        var redirect = CatalogueRedirect.TvShowToNewsShow("bbc-panorama", "BBC News", "Panorama");

        // Act
        var created = await Service.CreateCatalogueRedirect(redirect);

        // Assert
        created.Should().BeTrue();
        _writes.Should().ContainSingle().Which.Should().BeEquivalentTo(
            new KVRecord { Key = "tv/bbc-panorama", Value = "news/BBC News/Panorama" });
        CatalogueRedirect.TvShowToNewsShow("Law & Order", "Desk & Co", "Fixture & Brief").NewName
            .Should().Be("news/Desk & Co/Fixture & Brief");
        System.Text.RegularExpressions.Regex.IsMatch(_writes[0].Value, @"^news/([^/]+)/([^/]+)$").Should().BeTrue();
    }

    [Fact(DisplayName =
        "A tv-to-news-show redirect shares the 'tv/' key space with a TV rename but its loop guard looks at the target key 'news/{organisation}/{show}': refused (nothing written) when that key is already a redirect source, in any case.")]
    public async Task tv_show_to_news_show_refuses_loop_on_the_target_key()
    {
        // Arrange
        _existing["news/synthetic org/synthetic show"] = "Elsewhere";

        // Act
        var created = await Service.CreateCatalogueRedirect(
            CatalogueRedirect.TvShowToNewsShow("Synthetic Old", "Synthetic Org", "Synthetic Show"));

        // Assert
        created.Should().BeFalse();
        _writes.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "A tv-to-news-show redirect is idempotent: when its own key already holds the same value it is written again (a KV put) and still reported as created, so a retried move does not fail.")]
    public async Task tv_show_to_news_show_rewrite_is_idempotent()
    {
        // Arrange
        _existing["tv/Synthetic Old"] = "news/Synthetic Org/Synthetic Show";

        // Act
        var created = await Service.CreateCatalogueRedirect(
            CatalogueRedirect.TvShowToNewsShow("Synthetic Old", "Synthetic Org", "Synthetic Show"));

        // Assert
        created.Should().BeTrue();
        _writes.Should().ContainSingle().Which.Value.Should().Be("news/Synthetic Org/Synthetic Show");
    }

    [Fact(DisplayName =
        "When a TV show moves to a news show, an earlier rename chain tv/{A} -> {B} is repointed to the same news value, so /tv/{A} and /tv/{A}/{id} reach the news show in one hop, as /tv/{B} does (#1774).")]
    public async Task chain_resolves_to_the_news_show_in_one_hop_for_list_and_item_urls()
    {
        // Arrange
        var moved = CatalogueRedirect.TvShowToNewsShow("Synthetic B", "Synthetic Org", "Synthetic Show");
        _existing["tv/Synthetic A"] = "Synthetic B";
        await Service.CreateCatalogueRedirect(moved);
        WebsiteTarget("Synthetic A", null).Should().BeNull("a bare value is a second hop until repointed");

        // Act
        var repointed = await Service.RepointTvRedirects(moved);

        // Assert
        repointed.Should().Equal("tv/Synthetic A");
        WebsiteTarget("Synthetic A", null).Should().Be("/news/Synthetic Org/Synthetic Show");
        WebsiteTarget("Synthetic A", "item1").Should().Be("/news/Synthetic Org/Synthetic Show/item1");
        WebsiteTarget("Synthetic B", "item1").Should().Be("/news/Synthetic Org/Synthetic Show/item1");
    }

    [Fact(DisplayName =
        "Repointing matches the old TV show name case-insensitively and repoints a longer chain's every key that names it, in one write.")]
    public async Task repoints_every_matching_key_ignoring_case_in_one_write()
    {
        // Arrange
        var moved = CatalogueRedirect.TvShowToNewsShow("Synthetic B", "Synthetic Org", "Synthetic Show");
        _existing["tv/Synthetic A"] = "synthetic b";
        _existing["tv/Synthetic A2"] = "SYNTHETIC B";
        _existing["tv/Synthetic B"] = moved.NewName;

        // Act
        var repointed = await Service.RepointTvRedirects(moved);

        // Assert
        repointed.Should().BeEquivalentTo(["tv/Synthetic A", "tv/Synthetic A2"]);
        _bulkWrites.Should().OnlyContain(record => record.Value == moved.NewName);
        _kv.Verify(k => k.Write(It.IsAny<IEnumerable<KVRecord>>(), Namespace), Times.Once);
    }

    [Fact(DisplayName =
        "Repointing leaves unrelated keys alone: other TV renames, podcast, news organisation, film and news show keys, and keys of another kind whose value is the old name.")]
    public async Task does_not_repoint_unrelated_keys()
    {
        // Arrange
        var moved = CatalogueRedirect.TvShowToNewsShow("Synthetic B", "Synthetic Org", "Synthetic Show");
        _existing["tv/Synthetic Other"] = "Synthetic C";
        _existing["Synthetic B"] = "Synthetic Podcast";
        _existing["Synthetic Podcast Old"] = "Synthetic B";
        _existing["news/Synthetic Org Old"] = "Synthetic B";
        _existing["film/Synthetic Film"] = "Synthetic B";
        _existing["newsshow/Synthetic Show Old"] = "Synthetic B";
        _existing["tv/Synthetic Moved Elsewhere"] = "news/Synthetic Org/Synthetic B";
        var before = new Dictionary<string, string>(_existing);

        // Act
        var repointed = await Service.RepointTvRedirects(moved);

        // Assert
        repointed.Should().BeEmpty();
        _bulkWrites.Should().BeEmpty();
        _existing.Should().BeEquivalentTo(before);
    }

    [Fact(DisplayName =
        "Repointing is idempotent: a second run after the keys were repointed writes nothing, and the moved key tv/{old} itself is never rewritten.")]
    public async Task repoint_is_idempotent()
    {
        // Arrange
        var moved = CatalogueRedirect.TvShowToNewsShow("Synthetic B", "Synthetic Org", "Synthetic Show");
        _existing["tv/Synthetic A"] = "Synthetic B";
        _existing[moved.Key] = moved.NewName;
        await Service.RepointTvRedirects(moved);
        _bulkWrites.Clear();

        // Act
        var again = await Service.RepointTvRedirects(moved);

        // Assert
        again.Should().BeEmpty();
        _bulkWrites.Should().BeEmpty();
        _existing["tv/Synthetic A"].Should().Be(moved.NewName);
        _existing[moved.Key].Should().Be(moved.NewName);
    }

    [Fact(DisplayName =
        "A longer chain tv/{X} -> {A} -> {B} (B then moved to a news show) is repointed whole in one write, so /tv/{X} and /tv/{X}/{id} are one hop too; a cycle among the chain keys cannot loop.")]
    public async Task three_hop_chain_is_repointed_whole_and_a_cycle_terminates()
    {
        // Arrange
        var moved = CatalogueRedirect.TvShowToNewsShow("Synthetic B", "Synthetic Org", "Synthetic Show");
        _existing["tv/Synthetic A"] = "Synthetic B";
        _existing["tv/Synthetic X"] = "Synthetic A";
        _existing["tv/Synthetic Y"] = "Synthetic X";
        _existing["tv/Synthetic X2"] = "Synthetic Y";
        _existing["tv/Synthetic Y"] = "Synthetic X";
        _existing["tv/Synthetic Cycle1"] = "Synthetic Cycle2";
        _existing["tv/Synthetic Cycle2"] = "Synthetic Cycle1";
        await Service.CreateCatalogueRedirect(moved);

        // Act
        var repointed = await Service.RepointTvRedirects(moved);

        // Assert
        repointed.Should().BeEquivalentTo(["tv/Synthetic A", "tv/Synthetic X", "tv/Synthetic Y", "tv/Synthetic X2"]);
        WebsiteTarget("Synthetic X", "item1").Should().Be("/news/Synthetic Org/Synthetic Show/item1");
        WebsiteTarget("Synthetic X2", null).Should().Be("/news/Synthetic Org/Synthetic Show");
        _existing["tv/Synthetic Cycle1"].Should().Be("Synthetic Cycle2");
        _kv.Verify(k => k.Write(It.IsAny<IEnumerable<KVRecord>>(), Namespace), Times.Once);
    }

    [Fact(DisplayName =
        "Loop guard: a self-referencing tv key (tv/{B} -> {B} where B is the old name) is never rewritten, and a key already holding the news value is not written again.")]
    public async Task repoint_skips_self_referencing_and_already_repointed_keys()
    {
        // Arrange
        var moved = CatalogueRedirect.TvShowToNewsShow("Synthetic B", "Synthetic Org", "Synthetic Show");
        _existing["tv/synthetic b"] = "Synthetic B";
        _existing["tv/Synthetic Done"] = moved.NewName;

        // Act
        var repointed = await Service.RepointTvRedirects(moved);

        // Assert
        repointed.Should().BeEmpty();
        _bulkWrites.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "A failed KV write while repointing throws, so the move fails before any TV row is deleted; only a TV-show-to-news-show redirect may repoint.")]
    public async Task repoint_failure_throws_and_only_the_move_redirect_is_accepted()
    {
        // Arrange
        var moved = CatalogueRedirect.TvShowToNewsShow("Synthetic B", "Synthetic Org", "Synthetic Show");
        _existing["tv/Synthetic A"] = "Synthetic B";
        _bulkWriteSucceeds = false;

        // Act
        var failing = () => Service.RepointTvRedirects(moved);
        var wrongKind = () => Service.RepointTvRedirects(
            new CatalogueRedirect(CatalogueRedirectKind.TvShow, "Synthetic B", "Synthetic C"));

        // Assert
        await failing.Should().ThrowAsync<InvalidOperationException>();
        await wrongKind.Should().ThrowAsync<ArgumentException>();
    }

    [Theory(DisplayName =
        "Create guard (#1768): FindLiveCatalogueRedirect returns the stored newsshow/ key and value when the name is a redirect source, ignoring case, and nothing for no key or a key of another kind (podcast, news/, tv/, film/).")]
    [InlineData("newsshow/Synthetic Name", "Synthetic Name", true)]
    [InlineData("newsshow/synthetic name", "SYNTHETIC NAME", true)]
    [InlineData("Synthetic Name", "Synthetic Name", false)]
    [InlineData("news/Synthetic Name", "Synthetic Name", false)]
    [InlineData("tv/Synthetic Name", "Synthetic Name", false)]
    [InlineData("film/Synthetic Name", "Synthetic Name", false)]
    [InlineData("newsshow/Synthetic Other", "Synthetic Name", false)]
    public async Task find_live_news_show_redirect_matches_only_newsshow_keys_ignoring_case(
        string existingKey, string name, bool blocks)
    {
        // Arrange
        _existing[existingKey] = "Synthetic Target";

        // Act
        var found = await Service.FindLiveCatalogueRedirect(CatalogueRedirectKind.NewsShow, name);

        // Assert
        if (blocks)
        {
            found.Should().Be(new LiveCatalogueRedirect(existingKey, "Synthetic Target"));
        }
        else
        {
            found.Should().BeNull();
        }
    }

    [Theory(DisplayName =
        "Rename and create agree: for the same KV contents a name is refused as a news show create target exactly when the rename loop guard refuses it as a news show rename target (one shared read and rule).")]
    [InlineData("newsshow/Synthetic Name")]
    [InlineData("newsshow/synthetic name")]
    [InlineData("tv/Synthetic Name")]
    [InlineData("Synthetic Name")]
    [InlineData("newsshow/Synthetic Other")]
    public async Task rename_loop_guard_and_create_guard_agree(string existingKey)
    {
        // Arrange
        _existing[existingKey] = "Synthetic Target";

        // Act
        var renameSafe = await Service.IsCatalogueRedirectSafe(
            new CatalogueRedirect(CatalogueRedirectKind.NewsShow, "Synthetic Old", "Synthetic Name"));
        var createBlocked = await Service.FindLiveCatalogueRedirect(CatalogueRedirectKind.NewsShow, "Synthetic Name");

        // Assert
        (createBlocked is null).Should().Be(renameSafe);
    }

    [Fact(DisplayName =
        "When the KV read fails (an exception or a null response) the create guard throws, as the rename loop guard does, so a caller refuses instead of assuming the name is free.")]
    public async Task find_live_redirect_throws_when_the_kv_read_fails()
    {
        // Arrange
        var service = Service;
        _kv.Setup(k => k.GetAll(Namespace)).ThrowsAsync(new HttpRequestException("synthetic KV outage"));

        // Act
        var create = () => service.FindLiveCatalogueRedirect(CatalogueRedirectKind.NewsShow, "Synthetic Name");
        var rename = () => service.IsCatalogueRedirectSafe(
            new CatalogueRedirect(CatalogueRedirectKind.NewsShow, "Synthetic Old", "Synthetic Name"));

        // Assert
        await create.Should().ThrowAsync<HttpRequestException>();
        await rename.Should().ThrowAsync<HttpRequestException>();
        _kv.Setup(k => k.GetAll(Namespace)).ReturnsAsync((IDictionary<string, string>)null!);
        var nullResponse = () => service.FindLiveCatalogueRedirect(CatalogueRedirectKind.NewsShow, "Synthetic Name");
        await nullResponse.Should().ThrowAsync<InvalidOperationException>();
    }

    [Theory(DisplayName =
        "Create guard (#1787): FindLiveCatalogueRedirect for a news organisation returns the stored news/ key and value when the name is a redirect source, ignoring case, and nothing for no key or a key of another kind (podcast, newsshow/, tv/, film/).")]
    [InlineData("news/Synthetic Name", "Synthetic Name", true)]
    [InlineData("news/synthetic name", "SYNTHETIC NAME", true)]
    [InlineData("Synthetic Name", "Synthetic Name", false)]
    [InlineData("newsshow/Synthetic Name", "Synthetic Name", false)]
    [InlineData("tv/Synthetic Name", "Synthetic Name", false)]
    [InlineData("film/Synthetic Name", "Synthetic Name", false)]
    [InlineData("news/Synthetic Other", "Synthetic Name", false)]
    public async Task find_live_news_organisation_redirect_matches_only_news_keys_ignoring_case(
        string existingKey, string name, bool blocks)
    {
        // Arrange
        _existing[existingKey] = "Synthetic Target";

        // Act
        var found = await Service.FindLiveCatalogueRedirect(CatalogueRedirectKind.NewsOrganisation, name);

        // Assert
        if (blocks)
        {
            found.Should().Be(new LiveCatalogueRedirect(existingKey, "Synthetic Target"));
        }
        else
        {
            found.Should().BeNull();
        }
    }

    [Theory(DisplayName =
        "Rename and create agree for news organisations: for the same KV contents a name is refused as an organisation create target exactly when the rename loop guard refuses it as an organisation rename target.")]
    [InlineData("news/Synthetic Name")]
    [InlineData("news/synthetic name")]
    [InlineData("newsshow/Synthetic Name")]
    [InlineData("Synthetic Name")]
    [InlineData("news/Synthetic Other")]
    public async Task rename_loop_guard_and_create_guard_agree_for_news_organisations(string existingKey)
    {
        // Arrange
        _existing[existingKey] = "Synthetic Target";

        // Act
        var renameSafe = await Service.IsCatalogueRedirectSafe(
            new CatalogueRedirect(CatalogueRedirectKind.NewsOrganisation, "Synthetic Old", "Synthetic Name"));
        var createBlocked =
            await Service.FindLiveCatalogueRedirect(CatalogueRedirectKind.NewsOrganisation, "Synthetic Name");

        // Assert
        (createBlocked is null).Should().Be(renameSafe);
    }

    [Theory(DisplayName =
        "Create guard (#1790): FindLiveCatalogueRedirect for a TV show returns the stored tv/ key and value when the name is a redirect source, ignoring case, whichever of a TV show rename or a TV-show-to-news-show move wrote it (the one tv/ key), and nothing for no key or a key of another kind (podcast, news/, newsshow/, film/).")]
    [InlineData(CatalogueRedirectKind.TvShow, "tv/Synthetic Name", "Synthetic Name", true)]
    [InlineData(CatalogueRedirectKind.TvShow, "tv/synthetic name", "SYNTHETIC NAME", true)]
    [InlineData(CatalogueRedirectKind.TvShowToNewsShow, "tv/Synthetic Name", "Synthetic Name", true)]
    [InlineData(CatalogueRedirectKind.TvShowToNewsShow, "tv/synthetic name", "SYNTHETIC NAME", true)]
    [InlineData(CatalogueRedirectKind.TvShow, "Synthetic Name", "Synthetic Name", false)]
    [InlineData(CatalogueRedirectKind.TvShow, "news/Synthetic Name", "Synthetic Name", false)]
    [InlineData(CatalogueRedirectKind.TvShow, "newsshow/Synthetic Name", "Synthetic Name", false)]
    [InlineData(CatalogueRedirectKind.TvShow, "film/Synthetic Name", "Synthetic Name", false)]
    [InlineData(CatalogueRedirectKind.TvShow, "tv/Synthetic Other", "Synthetic Name", false)]
    public async Task find_live_tv_show_redirect_matches_only_tv_keys_ignoring_case(
        CatalogueRedirectKind kind, string existingKey, string name, bool blocks)
    {
        // Arrange
        _existing[existingKey] = "Synthetic Target";

        // Act
        var found = await Service.FindLiveCatalogueRedirect(kind, name);

        // Assert
        if (blocks)
        {
            found.Should().Be(new LiveCatalogueRedirect(existingKey, "Synthetic Target"));
        }
        else
        {
            found.Should().BeNull();
        }
    }

    [Theory(DisplayName =
        "Rename and create agree for TV shows: for the same KV contents a name is refused as a TV show create target exactly when the rename loop guard refuses it as a TV show rename target.")]
    [InlineData("tv/Synthetic Name")]
    [InlineData("tv/synthetic name")]
    [InlineData("news/Synthetic Name")]
    [InlineData("Synthetic Name")]
    [InlineData("tv/Synthetic Other")]
    public async Task rename_loop_guard_and_create_guard_agree_for_tv_shows(string existingKey)
    {
        // Arrange
        _existing[existingKey] = "Synthetic Target";

        // Act
        var renameSafe = await Service.IsCatalogueRedirectSafe(
            new CatalogueRedirect(CatalogueRedirectKind.TvShow, "Synthetic Old", "Synthetic Name"));
        var createBlocked =
            await Service.FindLiveCatalogueRedirect(CatalogueRedirectKind.TvShow, "Synthetic Name");

        // Assert
        (createBlocked is null).Should().Be(renameSafe);
    }

    [Theory(DisplayName =
        "Create guard (#1791): FindLiveCatalogueRedirect for a film returns the stored film/ key and value when the name is a redirect source, ignoring case, and nothing for no key or a key of another kind (podcast, news/, newsshow/, tv/).")]
    [InlineData("film/Synthetic Name", "Synthetic Name", true)]
    [InlineData("film/synthetic name", "SYNTHETIC NAME", true)]
    [InlineData("Synthetic Name", "Synthetic Name", false)]
    [InlineData("news/Synthetic Name", "Synthetic Name", false)]
    [InlineData("newsshow/Synthetic Name", "Synthetic Name", false)]
    [InlineData("tv/Synthetic Name", "Synthetic Name", false)]
    [InlineData("film/Synthetic Other", "Synthetic Name", false)]
    public async Task find_live_film_redirect_matches_only_film_keys_ignoring_case(
        string existingKey, string name, bool blocks)
    {
        // Arrange
        _existing[existingKey] = "Synthetic Target";

        // Act
        var found = await Service.FindLiveCatalogueRedirect(CatalogueRedirectKind.Film, name);

        // Assert
        if (blocks)
        {
            found.Should().Be(new LiveCatalogueRedirect(existingKey, "Synthetic Target"));
        }
        else
        {
            found.Should().BeNull();
        }
    }

    [Theory(DisplayName =
        "Rename and create agree for films: for the same KV contents a name is refused as a film create target exactly when the rename loop guard refuses it as a film rename target.")]
    [InlineData("film/Synthetic Name")]
    [InlineData("film/synthetic name")]
    [InlineData("tv/Synthetic Name")]
    [InlineData("Synthetic Name")]
    [InlineData("film/Synthetic Other")]
    public async Task rename_loop_guard_and_create_guard_agree_for_films(string existingKey)
    {
        // Arrange
        _existing[existingKey] = "Synthetic Target";

        // Act
        var renameSafe = await Service.IsCatalogueRedirectSafe(
            new CatalogueRedirect(CatalogueRedirectKind.Film, "Synthetic Old", "Synthetic Name"));
        var createBlocked =
            await Service.FindLiveCatalogueRedirect(CatalogueRedirectKind.Film, "Synthetic Name");

        // Assert
        (createBlocked is null).Should().Be(renameSafe);
    }
}
