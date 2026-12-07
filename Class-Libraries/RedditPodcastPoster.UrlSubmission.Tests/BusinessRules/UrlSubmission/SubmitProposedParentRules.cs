using FluentAssertions;
using RedditPodcastPoster.Episodes.TestSupport.Fixtures;
using RedditPodcastPoster.Models.News;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.Models.TvShows;
using RedditPodcastPoster.UrlSubmission.Categorisation;
using RedditPodcastPoster.UrlSubmission.Models;
using Xunit;

namespace RedditPodcastPoster.UrlSubmission.Tests.BusinessRules.UrlSubmission;

/// <summary>
/// Staged-submit proposed parent (#1211 / #1680, proposal §3.3): existing by owner or name, ambiguous, or a new draft.
/// </summary>
public class SubmitProposedParentRules
{
    private readonly DomainTestFixture _fixture = new();

    [Fact(DisplayName =
        "A rejected URL gets no proposed parent, because nothing is staged for it.")]
    public void rejected_url_has_no_parent()
    {
        // Arrange
        var guess = new SubmitGuess(SubmitClassification.NewsReport, SubmitGuessConfidence.High, [], [], Reject: true);

        // Act
        var proposed = SubmitProposedParentResolver.Propose(guess, new SubmitParentEvidence());

        // Assert
        proposed.Should().BeNull();
    }

    [Fact(DisplayName =
        "A film gets no proposed parent, because a film has no parent.")]
    public void film_has_no_parent()
    {
        // Arrange
        var evidence = new SubmitParentEvidence(ScrapedShowName: _fixture.CreateTitle());

        // Act
        var proposed = SubmitProposedParentResolver.Propose(Guess(SubmitClassification.Film), evidence);

        // Assert
        proposed.Should().BeNull();
    }

    [Fact(DisplayName =
        "A podcast episode whose owner is an existing podcast proposes that podcast, " +
        "because the owner route decides the parent before any name match.")]
    public void owner_podcast_is_the_existing_parent()
    {
        // Arrange
        var owner = _fixture.CreatePodcast();
        var evidence = new SubmitParentEvidence(OwnerPodcast: owner, PodcastsByName: [_fixture.CreatePodcast()]);

        // Act
        var proposed = SubmitProposedParentResolver.Propose(Guess(SubmitClassification.Episode), evidence);

        // Assert
        proposed!.Mode.Should().Be(SubmitProposedParentMode.Existing);
        proposed.Kind.Should().Be(SubmitProposedParentKind.Podcast);
        proposed.Existing!.Id.Should().Be(owner.Id);
    }

    [Fact(DisplayName =
        "A podcast episode with no owner and exactly one podcast of that name proposes that podcast, " +
        "because one case-insensitive name match is reused, as in today's submit.")]
    public void one_podcast_name_match_is_the_existing_parent()
    {
        // Arrange
        var match = _fixture.CreatePodcast();
        var evidence = new SubmitParentEvidence(PodcastsByName: [match]);

        // Act
        var proposed = SubmitProposedParentResolver.Propose(Guess(SubmitClassification.Episode), evidence);

        // Assert
        proposed!.Mode.Should().Be(SubmitProposedParentMode.Existing);
        proposed.Existing!.Id.Should().Be(match.Id);
        proposed.Existing.Name.Should().Be(match.Name);
    }

    [Fact(DisplayName =
        "A podcast episode with several podcasts of that name is Ambiguous and lists every candidate, " +
        "because today's submit refuses a first-match attach (409) and the curator must pick one.")]
    public void several_podcast_name_matches_are_ambiguous()
    {
        // Arrange
        var first = _fixture.CreatePodcast();
        var second = _fixture.CreatePodcast();
        var evidence = new SubmitParentEvidence(PodcastsByName: [first, second]);

        // Act
        var proposed = SubmitProposedParentResolver.Propose(Guess(SubmitClassification.Episode), evidence);

        // Assert
        proposed!.Mode.Should().Be(SubmitProposedParentMode.Ambiguous);
        proposed.Existing.Should().BeNull();
        proposed.Candidates.Select(x => x.Id).Should().Equal(first.Id, second.Id);
    }

    [Fact(DisplayName =
        "A podcast episode with no owner and no name match proposes a new podcast named after the platform show, " +
        "so nothing is created until the curator presses Add.")]
    public void no_podcast_match_is_a_new_podcast_draft()
    {
        // Arrange
        var ownerTitle = _fixture.CreateTitle();
        var evidence = new SubmitParentEvidence(OwnerTitle: ownerTitle, ScrapedShowName: _fixture.CreateTitle());

        // Act
        var proposed = SubmitProposedParentResolver.Propose(Guess(SubmitClassification.Episode), evidence);

        // Assert
        proposed!.Mode.Should().Be(SubmitProposedParentMode.New);
        proposed.Kind.Should().Be(SubmitProposedParentKind.Podcast);
        proposed.DraftName.Should().Be(ownerTitle);
        proposed.Existing.Should().BeNull();
    }

    [Fact(DisplayName =
        "A TV episode whose channel owner is an existing TV show proposes that show, " +
        "because the owner route decides the parent.")]
    public void owner_tv_show_is_the_existing_parent()
    {
        // Arrange
        var show = new TvShow(_fixture.CreateTitle());
        var evidence = new SubmitParentEvidence(OwnerParent: CatalogueParentMatch.For(show));

        // Act
        var proposed = SubmitProposedParentResolver.Propose(Guess(SubmitClassification.TvShowEpisode), evidence);

        // Assert
        proposed!.Mode.Should().Be(SubmitProposedParentMode.Existing);
        proposed.Kind.Should().Be(SubmitProposedParentKind.TvShow);
        proposed.Existing!.Id.Should().Be(show.Id);
    }

    [Fact(DisplayName =
        "When the curator files an item as a TV episode but its owner is a news organisation, that owner is not " +
        "proposed as the TV show, because a parent is only proposed for its own kind.")]
    public void owner_of_another_kind_is_not_proposed()
    {
        // Arrange
        var organisation = new NewsOrganisation(_fixture.CreateTitle());
        var showName = _fixture.CreateTitle();
        var evidence = new SubmitParentEvidence(OwnerParent: CatalogueParentMatch.For(organisation), ScrapedShowName: showName);

        // Act
        var proposed = SubmitProposedParentResolver.Propose(Guess(SubmitClassification.TvShowEpisode), evidence);

        // Assert
        proposed!.Mode.Should().Be(SubmitProposedParentMode.New);
        proposed.Kind.Should().Be(SubmitProposedParentKind.TvShow);
        proposed.DraftName.Should().Be(showName);
    }

    [Fact(DisplayName =
        "A new TV show is not named after a scraped show name that only repeats the platform publisher; the platform " +
        "title is used instead, because a publisher brand is never a series name (NonPodcastShowNameResolver).")]
    public void tv_show_draft_skips_a_publisher_brand()
    {
        // Arrange
        var brand = _fixture.CreateTitle();
        var ownerTitle = _fixture.CreateTitle();
        var evidence = new SubmitParentEvidence(ScrapedShowName: brand, Publisher: brand, OwnerTitle: ownerTitle);

        // Act
        var proposed = SubmitProposedParentResolver.Propose(Guess(SubmitClassification.TvShowEpisode), evidence);

        // Assert
        proposed!.DraftName.Should().Be(ownerTitle);
    }

    [Fact(DisplayName =
        "A TV episode with one TV show of the scraped name proposes that show, as today's submit reuses it.")]
    public void one_tv_show_name_match_is_the_existing_parent()
    {
        // Arrange
        var show = new TvShow(_fixture.CreateTitle());
        var evidence = new SubmitParentEvidence(TvShowsByName: [show], ScrapedShowName: show.Name);

        // Act
        var proposed = SubmitProposedParentResolver.Propose(Guess(SubmitClassification.TvShowEpisode), evidence);

        // Assert
        proposed!.Mode.Should().Be(SubmitProposedParentMode.Existing);
        proposed.Existing!.Id.Should().Be(show.Id);
    }

    [Theory(DisplayName =
        "A news report whose channel owner is a news organisation or news show proposes that parent with its own kind, " +
        "because news reports attach to either (#1616).")]
    [InlineData(false)]
    [InlineData(true)]
    public void owner_news_parent_is_the_existing_parent(bool newsShow)
    {
        // Arrange
        var match = newsShow
            ? CatalogueParentMatch.For(new NewsShow(_fixture.CreateTitle()))
            : CatalogueParentMatch.For(new NewsOrganisation(_fixture.CreateTitle()));
        var evidence = new SubmitParentEvidence(OwnerParent: match);

        // Act
        var proposed = SubmitProposedParentResolver.Propose(Guess(SubmitClassification.NewsReport), evidence);

        // Assert
        proposed!.Mode.Should().Be(SubmitProposedParentMode.Existing);
        proposed.Kind.Should().Be(newsShow ? SubmitProposedParentKind.NewsShow : SubmitProposedParentKind.NewsOrganisation);
        proposed.Existing!.Id.Should().Be(match.Parent.Id);
    }

    [Fact(DisplayName =
        "A news report with several news organisations of that name is Ambiguous, " +
        "because today's submit refuses a first-match attach and the curator must pick one.")]
    public void several_news_organisation_name_matches_are_ambiguous()
    {
        // Arrange
        var first = new NewsOrganisation(_fixture.CreateTitle());
        var second = new NewsOrganisation(first.Name.ToUpperInvariant());
        var evidence = new SubmitParentEvidence(NewsOrganisationsByName: [first, second]);

        // Act
        var proposed = SubmitProposedParentResolver.Propose(Guess(SubmitClassification.NewsReport), evidence);

        // Assert
        proposed!.Mode.Should().Be(SubmitProposedParentMode.Ambiguous);
        proposed.Kind.Should().Be(SubmitProposedParentKind.NewsOrganisation);
        proposed.Candidates.Select(x => x.Id).Should().Equal(first.Id, second.Id);
    }

    [Fact(DisplayName =
        "A new news organisation is named from the scraped show name, then the publisher, " +
        "the same order today's news submit uses.")]
    public void news_organisation_draft_uses_show_name_then_publisher()
    {
        // Arrange
        var publisher = _fixture.CreateTitle();
        var evidence = new SubmitParentEvidence(Publisher: publisher, OwnerTitle: _fixture.CreateTitle());

        // Act
        var proposed = SubmitProposedParentResolver.Propose(Guess(SubmitClassification.NewsReport), evidence);

        // Assert
        proposed!.Mode.Should().Be(SubmitProposedParentMode.New);
        proposed.Kind.Should().Be(SubmitProposedParentKind.NewsOrganisation);
        proposed.DraftName.Should().Be(publisher);
    }

    [Fact(DisplayName =
        "A removed existing parent is still proposed but flagged removed, " +
        "because today's submit refuses it and the curator needs to see why.")]
    public void removed_parent_is_flagged()
    {
        // Arrange
        var removed = _fixture.CreatePodcast(p => p.Removed = true);
        var evidence = new SubmitParentEvidence(OwnerPodcast: removed);

        // Act
        var proposed = SubmitProposedParentResolver.Propose(Guess(SubmitClassification.Episode), evidence);

        // Assert
        proposed!.Existing!.Removed.Should().BeTrue();
    }

    [Fact(DisplayName =
        "A new parent with no usable name has no draft name, so the dialog asks the curator for one.")]
    public void new_parent_without_a_name_has_no_draft_name()
    {
        // Arrange
        var evidence = new SubmitParentEvidence(ScrapedShowName: "  ");

        // Act
        var proposed = SubmitProposedParentResolver.Propose(Guess(SubmitClassification.TvShowEpisode), evidence);

        // Assert
        proposed!.Mode.Should().Be(SubmitProposedParentMode.New);
        proposed.DraftName.Should().BeNull();
    }

    private static SubmitGuess Guess(string kind) =>
        new(kind, SubmitGuessConfidence.High, [], []);
}
