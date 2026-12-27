using FluentAssertions;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.ContentKinds;
using RedditPodcastPoster.UrlShortening.Extensions;
using Xunit;

namespace Indexer.Tests.BusinessRules;

public class CatalogueShortIdRules
{
    private readonly DomainTestFixture _fixture = new();

    [Fact(DisplayName =
        "A podcast episode short id stays the unprefixed GUID encoding, " +
        "so existing share links keep resolving.")]
    public void podcast_short_id_matches_the_unprefixed_guid()
    {
        // Arrange
        var id = _fixture.CreateGuid();

        // Act
        var encoded = CatalogueShortId.Encode(id, "Episode");
        var decoded = CatalogueShortId.TryDecode(encoded, out var roundTrip, out var kind);

        // Assert
        encoded.Should().Be(id.ToBase64());
        decoded.Should().BeTrue();
        roundTrip.Should().Be(id);
        kind.Should().BeNull();
    }

    [Fact(DisplayName =
        "A missing kind stays the same unprefixed podcast short id as Episode, " +
        "so an omitted content kind does not look like Film, TV, or News.")]
    public void omitted_kind_matches_the_episode_short_id()
    {
        // Arrange
        var id = _fixture.CreateGuid();

        // Act
        var omitted = CatalogueShortId.Encode(id, null);
        var episode = CatalogueShortId.Encode(id, "Episode");

        // Assert
        omitted.Should().Be(id.ToBase64());
        omitted.Should().Be(episode);
    }

    [Theory(DisplayName =
        "An unknown kind, including Movie and the wrong case, throws " +
        "instead of minting a podcast short id.")]
    [InlineData("Movie")]
    [InlineData("film")]
    [InlineData("movie")]
    [InlineData("newsreport")]
    [InlineData("")]
    public void unknown_kind_throws_instead_of_a_podcast_short_id(string contentKind)
    {
        // Arrange
        var id = _fixture.CreateGuid();
        var slug = _fixture.CreateTitle();

        // Act
        var encode = () => CatalogueShortId.Encode(id, contentKind);
        var path = () => CatalogueShortId.PlayablePath(slug, id, contentKind);

        // Assert
        encode.Should().Throw<ArgumentException>()
            .Which.Message.Should().Be($"Unknown catalogue content kind \"{contentKind}\".");
        path.Should().Throw<ArgumentException>()
            .Which.Message.Should().Be($"Unknown catalogue content kind \"{contentKind}\".");
    }

    [Theory(DisplayName =
        "Film, TV, and News short ids prepend f, t, or n before the GUID bytes, " +
        "and decode back to that kind.")]
    [InlineData(CatalogueShortId.Film, (byte)'f')]
    [InlineData(CatalogueShortId.TvShowEpisode, (byte)'t')]
    [InlineData(CatalogueShortId.NewsReport, (byte)'n')]
    public void kind_prefix_round_trips(string contentKind, byte prefix)
    {
        // Arrange
        var id = _fixture.CreateGuid();

        // Act
        var encoded = CatalogueShortId.Encode(id, contentKind);
        var decoded = CatalogueShortId.TryDecode(encoded, out var roundTrip, out var kind);
        var bytes = DecodeUrlBase64(encoded);

        // Assert
        decoded.Should().BeTrue();
        roundTrip.Should().Be(id);
        kind.Should().Be(contentKind);
        bytes[0].Should().Be(prefix);
        bytes.Should().HaveCount(17);
    }

    [Fact(DisplayName =
        "An existing unprefixed short link keeps its key, and a guid now stored as Film, TV, or News " +
        "resolves to that kind's path.")]
    public void legacy_short_link_redirects_when_the_guid_changes_kind()
    {
        // Arrange
        var id = _fixture.CreateGuid();
        const string slug = "current-slug";
        var legacyKey = id.ToBase64();

        // Act
        var film = CatalogueShortId.MovedPlayablePath(slug, id, CatalogueShortId.Film);
        var episode = CatalogueShortId.MovedPlayablePath(slug, id, "Episode");

        // Assert
        CatalogueShortId.TryDecode(legacyKey, out var legacyId, out var legacyKind).Should().BeTrue();
        legacyId.Should().Be(id);
        legacyKind.Should().BeNull();
        film.Should().Be($"/film/{slug}/{CatalogueShortId.Encode(id, CatalogueShortId.Film)}");
        episode.Should().BeNull();
    }

    [Fact(DisplayName =
        "A film playable path keeps an apostrophe, parentheses, !, and * literal " +
        "and still percent-encodes space, +, and ?.")]
    public void film_path_encodes_the_slug_like_the_site()
    {
        // Arrange
        var id = _fixture.CreateGuid();
        const string slug = "Director's Cut (1984)!*+?";

        // Act
        var path = CatalogueShortId.PlayablePath(slug, id, CatalogueShortId.Film);

        // Assert
        path.Should().Be(
            $"/film/Director's%20Cut%20(1984)!*%2B%3F/{CatalogueShortId.Encode(id, CatalogueShortId.Film)}");
    }

    [Fact(DisplayName =
        "A news report under a show is /news/{outlet}/{show}/{n-short-id} with both names encoded like a playable slug, " +
        "and a desk report stays /news/{outlet}/{n-short-id}, because #1652 nests a show under its outlet and the flat show path is never built.")]
    public void news_show_report_path_nests_the_show_under_the_outlet()
    {
        // Arrange
        var id = _fixture.CreateGuid();
        const string outlet = "Director's Cut (1984)!*+?";
        const string show = "A Show & Co";

        // Act
        var nested = CatalogueShortId.NewsShowReportPath(outlet, show, id);
        var desk = CatalogueShortId.PlayablePath(outlet, id, CatalogueShortId.NewsReport);

        // Assert
        var shortId = CatalogueShortId.Encode(id, CatalogueShortId.NewsReport);
        nested.Should().Be($"/news/Director's%20Cut%20(1984)!*%2B%3F/A%20Show%20%26%20Co/{shortId}");
        desk.Should().Be($"/news/Director's%20Cut%20(1984)!*%2B%3F/{shortId}");
        CatalogueShortId.TryDecode(nested.Split('/')[^1], out var decodedId, out var kind).Should().BeTrue();
        decodedId.Should().Be(id);
        kind.Should().Be(CatalogueShortId.NewsReport);
    }

    [Theory(DisplayName =
        "A nested news show path refuses a blank outlet or show, because a blank segment would emit a flat or broken path.")]
    [InlineData("", "show")]
    [InlineData("   ", "show")]
    [InlineData("outlet", "")]
    [InlineData("outlet", " ")]
    public void news_show_report_path_refuses_blank_segments(string outlet, string show)
    {
        // Arrange
        var id = _fixture.CreateGuid();

        // Act
        var path = () => CatalogueShortId.NewsShowReportPath(outlet, show, id);

        // Assert
        path.Should().Throw<ArgumentException>();
    }

    [Fact(DisplayName =
        "A TV show page path is /tv/{name} with the name encoded like a playable slug and no short id, " +
        "because the site addresses a TV show by name only.")]
    public void tv_show_path_encodes_the_name_like_the_site()
    {
        // Arrange
        const string name = "Director's Cut (1984)!*+?";

        // Act
        var path = CatalogueShortId.TvShowPath(name);

        // Assert
        path.Should().Be("/tv/Director's%20Cut%20(1984)!*%2B%3F");
    }
    [Fact(DisplayName =
        "ContentKind.Episode and the string name Episode both build /podcast with the same short id, " +
        "because the string overload only parses into the enum (route root is podcast, not Episode).")]
    public void episode_enum_and_string_paths_match()
    {
        // Arrange
        var id = _fixture.CreateGuid();
        const string slug = "plain-slug";

        // Act
        var fromEnum = CatalogueShortId.PlayablePath(slug, id, ContentKind.Episode);
        var fromName = CatalogueShortId.PlayablePath(slug, id, nameof(ContentKind.Episode));
        var fromNull = CatalogueShortId.PlayablePath(slug, id, (string?)null);

        // Assert
        fromEnum.Should().Be(fromName);
        fromEnum.Should().Be(fromNull);
        fromEnum.Should().Be($"/podcast/{slug}/{id.ToBase64()}");
    }

    private static byte[] DecodeUrlBase64(string shortId)
    {
        var padded = shortId.Replace('-', '/').Replace('_', '+');
        padded = padded.PadRight(padded.Length + (4 - padded.Length % 4) % 4, '=');
        return Convert.FromBase64String(padded);
    }
}
