using FluentAssertions;
using RedditPodcastPoster.Models.Social;
using RedditPodcastPoster.People.Factories;

namespace RedditPodcastPoster.People.Tests.BusinessRules;

/// <summary>#1897: one server-side normaliser for every Twitter / Bluesky handle field.</summary>
public class SocialHandleRules
{
    [Theory(DisplayName = "A Twitter handle without a leading @ is saved with one")]
    [InlineData("sheffieldstar", "@sheffieldstar")]
    [InlineData("  sheffieldstar  ", "@sheffieldstar")]
    [InlineData("@@sheffieldstar", "@sheffieldstar")]
    public void twitter_handle_without_at_gains_one(string input, string expected)
    {
        // Arrange

        // Act
        var result = SocialHandle.Normalise(input, SocialNetwork.Twitter);

        // Assert
        result.Should().Be(expected);
    }

    [Theory(DisplayName = "A handle that already has a leading @ is unchanged (idempotent)")]
    [InlineData("@sheffieldstar", SocialNetwork.Twitter)]
    [InlineData("@a @b", SocialNetwork.Twitter)]
    [InlineData("@name.example.com", SocialNetwork.Bluesky)]
    [InlineData("@handle.bsky.social", SocialNetwork.Bluesky)]
    public void normalise_is_idempotent(string input, SocialNetwork network)
    {
        // Arrange

        // Act
        var once = SocialHandle.Normalise(input, network);
        var twice = SocialHandle.Normalise(once, network);

        // Assert
        once.Should().Be(input);
        twice.Should().Be(once);
    }

    [Theory(DisplayName = "Several space-separated handles are each prefixed with @")]
    [InlineData("one two @three", "@one @two @three")]
    [InlineData("one,two", "@one @two")]
    public void each_handle_is_prefixed(string input, string expected)
    {
        // Arrange

        // Act
        var result = SocialHandle.Normalise(input, SocialNetwork.Twitter);

        // Assert
        result.Should().Be(expected);
    }

    [Fact(DisplayName = "Surrounding whitespace and repeated spaces in a handle field are removed")]
    public void whitespace_is_removed()
    {
        // Arrange

        // Act
        var result = SocialHandle.Normalise("  @a \t  b\n", SocialNetwork.Twitter);

        // Assert
        result.Should().Be("@a @b");
    }

    [Theory(DisplayName = "A twitter.com or x.com profile URL becomes the @ handle")]
    [InlineData("https://twitter.com/sheffieldstar", "@sheffieldstar")]
    [InlineData("https://www.x.com/sheffieldstar/status/1?s=20", "@sheffieldstar")]
    [InlineData("https://x.com/@sheffieldstar", "@sheffieldstar")]
    public void twitter_url_becomes_handle(string input, string expected)
    {
        // Arrange

        // Act
        var result = SocialHandle.Normalise(input, SocialNetwork.Twitter);

        // Assert
        result.Should().Be(expected);
    }

    [Fact(DisplayName = "A bsky.app profile URL becomes the @ handle")]
    public void bluesky_url_becomes_handle()
    {
        // Arrange

        // Act
        var result = SocialHandle.Normalise("https://bsky.app/profile/name.bsky.social/post/abc", SocialNetwork.Bluesky);

        // Assert
        result.Should().Be("@name.bsky.social");
    }

    [Fact(DisplayName = "A dotted Bluesky domain handle is unchanged apart from one leading @")]
    public void bluesky_custom_domain_is_kept()
    {
        // Arrange

        // Act
        var result = SocialHandle.Normalise("name.example.com", SocialNetwork.Bluesky);

        // Assert
        result.Should().Be("@name.example.com");
    }

    [Theory(DisplayName = "A missing @ on a dotted Bluesky handle is added and nothing else changes")]
    [InlineData("thestar.bsky.social", "@thestar.bsky.social")]
    [InlineData("@TheStar.Example.com", "@TheStar.Example.com")]
    [InlineData("  @@a.example.com  b.example.com ", "@a.example.com @b.example.com")]
    public void dotted_bluesky_handle_only_gains_at(string input, string expected)
    {
        // Arrange

        // Act
        var result = SocialHandle.Normalise(input, SocialNetwork.Bluesky);
        var again = SocialHandle.Normalise(result, SocialNetwork.Bluesky);
        var error = SocialHandle.Validate(input, SocialNetwork.Bluesky);

        // Assert
        result.Should().Be(expected);
        again.Should().Be(expected);
        error.Should().BeNull();
    }

    [Theory(DisplayName = "A bare no-dot Bluesky name is rejected with a message naming blueskyHandle and is never completed")]
    [InlineData("thestar")]
    [InlineData("@thestar")]
    [InlineData("ok.example.com thestar")]
    public void bare_bluesky_name_is_rejected(string input)
    {
        // Arrange

        // Act
        var error = SocialHandle.Validate(input, SocialNetwork.Bluesky);
        var normalised = SocialHandle.Normalise(input, SocialNetwork.Bluesky);

        // Assert
        error.Should().Contain("blueskyHandle").And.Contain("thestar");
        normalised.Should().NotContain("bsky.social");
    }

    [Theory(DisplayName = "A lone @ or an empty field clears the handle")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("@")]
    [InlineData("@ @")]
    public void lone_at_or_empty_clears(string input)
    {
        // Arrange

        // Act
        var normalised = SocialHandle.Normalise(input, SocialNetwork.Twitter);
        var person = PersonFactory.NormalizeHandle(input, SocialNetwork.Twitter);

        // Assert
        normalised.Should().BeEmpty();
        person.Should().BeNull();
    }

    [Fact(DisplayName = "A null handle stays null")]
    public void null_stays_null()
    {
        // Arrange

        // Act
        var result = SocialHandle.Normalise(null, SocialNetwork.Twitter);

        // Assert
        result.Should().BeNull();
    }

    [Fact(DisplayName = "Duplicate handles are collapsed ignoring case, keeping the first spelling")]
    public void duplicates_are_collapsed()
    {
        // Arrange

        // Act
        var result = SocialHandle.Normalise("@Foo foo @FOO bar", SocialNetwork.Twitter);

        // Assert
        result.Should().Be("@Foo @bar");
    }

    [Theory(DisplayName = "A Twitter handle with invalid characters or over 15 characters is rejected")]
    [InlineData("has-dash")]
    [InlineData("sixteen_chars_xxx")]
    [InlineData("ok @bad.dot")]
    public void invalid_twitter_name_is_rejected(string input)
    {
        // Arrange

        // Act
        var error = SocialHandle.Validate(input, SocialNetwork.Twitter);

        // Assert
        error.Should().NotBeNull();
    }

    [Theory(DisplayName = "A valid Twitter handle and a Bluesky domain handle are accepted")]
    [InlineData("sheffieldstar", SocialNetwork.Twitter)]
    [InlineData("@fifteen_chars_a", SocialNetwork.Twitter)]
    [InlineData("name.example.com", SocialNetwork.Bluesky)]
    public void valid_handles_are_accepted(string input, SocialNetwork network)
    {
        // Arrange

        // Act
        var error = SocialHandle.Validate(input, network);

        // Assert
        error.Should().BeNull();
    }

    [Fact(DisplayName = "Person handles normalise through the shared function")]
    public void person_handles_use_the_shared_function()
    {
        // Arrange
        var factory = new PersonFactory();

        // Act
        var person = factory.Create("Jane Doe", null, "https://x.com/janedoe janedoe", "Jane.example.com");

        // Assert
        person.TwitterHandle.Should().Be("@janedoe");
        person.BlueskyHandle.Should().Be("@Jane.example.com");
    }

    [Theory(DisplayName = "A bsky.app URL or a trailing dot on a Bluesky handle is normalised when a person is created")]
    [InlineData("https://bsky.app/profile/jane.bsky.social", "@jane.bsky.social")]
    [InlineData("jane.bsky.social.", "@jane.bsky.social")]
    public void person_create_normalises_bluesky_with_bluesky_rules(string input, string expected)
    {
        // Arrange
        var factory = new PersonFactory();

        // Act
        var person = factory.Create("Jane Doe", null, null, input);

        // Assert
        person.BlueskyHandle.Should().Be(expected);
    }

    [Theory(DisplayName = "A twitter.com or x.com URL that is not a profile (intent, home, search, i, hashtag and so on) is rejected, never turned into a handle")]
    [InlineData("https://twitter.com/intent/user?screen_name=x")]
    [InlineData("https://x.com/home")]
    [InlineData("https://x.com/search?q=a")]
    [InlineData("https://x.com/i/flow/login")]
    [InlineData("https://x.com/hashtag/cult")]
    [InlineData("https://x.com/share")]
    [InlineData("https://x.com/explore")]
    [InlineData("https://x.com/settings")]
    [InlineData("https://x.com/notifications")]
    [InlineData("https://x.com/messages")]
    [InlineData("https://x.com/login")]
    public void reserved_twitter_url_segment_is_rejected(string input)
    {
        // Arrange

        // Act
        var error = SocialHandle.Validate(input, SocialNetwork.Twitter);

        // Assert
        error.Should().Contain("twitterHandle");
    }

    [Theory(DisplayName = "A Bluesky handle must be a domain of dot-separated labels, so a URL, a slash, a colon or an empty label is rejected")]
    [InlineData("https://x.com/foo")]
    [InlineData("a/b.example.com")]
    [InlineData("a:b.example.com")]
    [InlineData("foo..bar.com")]
    [InlineData("-a.example.com")]
    public void non_domain_bluesky_handle_is_rejected(string input)
    {
        // Arrange

        // Act
        var error = SocialHandle.Validate(input, SocialNetwork.Bluesky);

        // Assert
        error.Should().Contain("blueskyHandle");
    }

    [Theory(DisplayName = "A dotted Bluesky domain handle, including dashes and many labels, is accepted")]
    [InlineData("name.bsky.social")]
    [InlineData("a-b.example.co.uk")]
    [InlineData("@a-b.example.com")]
    public void domain_bluesky_handle_is_accepted(string input)
    {
        // Arrange

        // Act
        var error = SocialHandle.Validate(input, SocialNetwork.Bluesky);

        // Assert
        error.Should().BeNull();
    }
}
