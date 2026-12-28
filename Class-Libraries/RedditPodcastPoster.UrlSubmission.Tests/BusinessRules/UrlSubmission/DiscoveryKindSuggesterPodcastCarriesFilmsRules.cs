using System.Linq.Expressions;
using FluentAssertions;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.Catalogue.Authority;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Models.Discovery;
using RedditPodcastPoster.Models.Films;
using RedditPodcastPoster.Models.News;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.Models.TvShows;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.Tmdb.Clients;
using RedditPodcastPoster.Tmdb.Models;
using RedditPodcastPoster.UrlSubmission.Categorisation;
using RedditPodcastPoster.UrlSubmission.Models;
using RedditPodcastPoster.UrlSubmission.Services;
using Xunit;

namespace RedditPodcastPoster.UrlSubmission.Tests.BusinessRules.UrlSubmission;

/// <summary>
/// #1872: #1873 / #1907 offered an existing film only for results owned by a news organisation, news show or TV show.
/// A podcast-owned result (Real Stories, Manic) is covered only when the curator flags the podcast
/// <c>carriesFilms</c>. Suggestion only: the curator still selects <c>catalogue:film:&lt;id&gt;</c>.
/// </summary>
public class DiscoveryKindSuggesterPodcastCarriesFilmsRules
{
    private const string ShowId = "podcastSpotifyShow";

    [Fact(DisplayName =
        "SuggestAsync offers an existing film on an exact title match for a result of a podcast flagged carriesFilms, because #1907 only covered news, news-show and TV-owned results (Manic on Real Stories, #1872).")]
    public async Task flagged_podcast_exact_title_offers_the_film()
    {
        // Arrange
        var mocker = Setup(Holder(carriesFilms: true), out var films);
        var film = new Film("Manic") { Id = Guid.NewGuid(), Length = TimeSpan.FromMinutes(90) };
        film.SetRelease(CatalogueRelease.FromYear(2017));
        films.Setup(x => x.GetAll()).Returns(new[] { film }.ToAsyncEnumerable());
        var suggester = mocker.CreateInstance<DiscoveryKindSuggester>();

        // Act
        var hold = await suggester.SuggestAsync(Result("Manic"));

        // Assert
        hold.Should().NotBeNull();
        hold!.Target.Should().Be("film");
        hold.Candidates.Should().ContainSingle().Which.Key.Should().Be(DiscoveryKindKeys.Film(film.Id));
        mocker.GetMock<ITmdbClient>().Verify(
            x => x.SearchMoviesAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact(DisplayName =
        "SuggestAsync gives a result of an unflagged podcast exactly what it got before #1872 (the word-bounded catalogue film hint), because the flag only widens behaviour and never removes an existing hint.")]
    public async Task unflagged_podcast_keeps_the_previous_looser_film_hint()
    {
        // Arrange
        var mocker = Setup(Holder(carriesFilms: null), out var films);
        var film = new Film("The Manic Cult Leader") { Id = Guid.NewGuid(), Length = TimeSpan.FromMinutes(90) };
        films.Setup(x => x.GetAll()).Returns(new[] { film }.ToAsyncEnumerable());
        var suggester = mocker.CreateInstance<DiscoveryKindSuggester>();

        // Act
        var hold = await suggester.SuggestAsync(Result("Our Father, The Manic Cult Leader"));

        // Assert
        hold.Should().NotBeNull();
        hold!.Candidates.Should().ContainSingle(c => c.Key == DiscoveryKindKeys.Film(film.Id));
    }

    [Fact(DisplayName =
        "SuggestAsync still searches TMDB for a result of an unflagged podcast, because the flag only widens behaviour and a film-backed show that is not flagged keeps its TMDB hint.")]
    public async Task unflagged_podcast_keeps_the_tmdb_hint()
    {
        // Arrange
        var mocker = Setup(Holder(carriesFilms: null), out _);
        var tmdb = mocker.GetMock<ITmdbClient>();
        tmdb.Setup(x => x.SearchMoviesAsync("Night Film", It.IsAny<CancellationToken>()))
            .ReturnsAsync([new TmdbSearchHit(9, "Night Film", TmdbTitleKind.Movie, 2020)]);
        tmdb.Setup(x => x.GetMovieMetadataAsync(9, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new TmdbMovieMetadata(9, "Night Film", null, "A film.", 93, new DateOnly(2020, 1, 1), null, []));
        var suggester = mocker.CreateInstance<DiscoveryKindSuggester>();

        // Act
        var hold = await suggester.SuggestAsync(Result("Night Film", TimeSpan.FromMinutes(95)));

        // Assert
        hold.Should().NotBeNull();
        tmdb.Verify(x => x.SearchMoviesAsync("Night Film", It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact(DisplayName =
        "SuggestAsync offers no film for a flagged podcast when no film's title equals the result title, because only an exact normalised title counts and a flagged podcast with no matching film has nothing to offer.")]
    public async Task flagged_podcast_without_a_matching_film_offers_none()
    {
        // Arrange
        var mocker = Setup(Holder(carriesFilms: true), out var films);
        var film = new Film("Fe") { Id = Guid.NewGuid() };
        films.Setup(x => x.GetAll()).Returns(new[] { film }.ToAsyncEnumerable());
        var suggester = mocker.CreateInstance<DiscoveryKindSuggester>();

        // Act
        var hold = await suggester.SuggestAsync(Result("Faith"));

        // Assert
        hold.Should().BeNull();
    }

    [Fact(DisplayName =
        "SuggestAsync gives a flagged podcast only a hold of candidates and never selects one, because the curator must choose the film through kindDecisions and selectedKindKeys (never auto-attach).")]
    public async Task flagged_podcast_suggestion_is_not_pre_selected()
    {
        // Arrange
        var mocker = Setup(Holder(carriesFilms: true), out var films);
        var film = new Film("Manic") { Id = Guid.NewGuid() };
        films.Setup(x => x.GetAll()).Returns(new[] { film }.ToAsyncEnumerable());
        var suggester = mocker.CreateInstance<DiscoveryKindSuggester>();

        // Act
        var hold = await suggester.SuggestAsync(Result("Manic"));

        // Assert
        hold!.Candidates.Should().OnlyContain(c => c.Kind == CatalogueAuthorityCandidate.FilmKind);
        mocker.GetMock<IFilmRepository>().Verify(x => x.Save(It.IsAny<Film>()), Times.Never);
        mocker.GetMock<IPodcastRepository>().Verify(x => x.Save(It.IsAny<Podcast>()), Times.Never);
    }

    [Theory(DisplayName =
        "SuggestAsync offers a flagged podcast a film whose two-or-more-word title appears as whole words inside a longer title, because a distinctive title identifies the film (#1938).")]
    [InlineData("The Manson Massacre", "Revisiting The Manson Massacre tonight")]
    [InlineData("Holy Hell", "Survivors on Holy Hell, ten years later")]
    [InlineData("Heaven's Gate Story", "Watching Heaven\u2019s Gate Story with a member")]
    public async Task flagged_podcast_distinctive_title_inside_a_longer_title_is_offered(string name, string title)
    {
        // Arrange
        var mocker = Setup(Holder(carriesFilms: true), out var films);
        var film = Film(name);
        films.Setup(x => x.GetAll()).Returns(new[] { film }.ToAsyncEnumerable());
        var suggester = mocker.CreateInstance<DiscoveryKindSuggester>();

        // Act
        var hold = await suggester.SuggestAsync(Result(title));

        // Assert
        hold!.Candidates.Should().ContainSingle(c => c.Key == DiscoveryKindKeys.Film(film.Id));
    }

    [Theory(DisplayName =
        "SuggestAsync never offers a one-word film title on a word match, with or without a leading article or a number, so \"Our Father, The Manic Cult Leader\" offers nothing for \"Manic\" (#1938).")]
    [InlineData("Manic", "Our Father, The Manic Cult Leader")]
    [InlineData("Faith", "Losing Faith in the church")]
    [InlineData("The Cult", "Life After The Cult")]
    [InlineData("Children", "Inside the Children of God")]
    [InlineData("Waco 1993", "What happened at Waco 1993 and after")]
    public async Task flagged_podcast_one_word_title_is_never_offered_on_a_word_match(string name, string title)
    {
        // Arrange
        var mocker = Setup(Holder(carriesFilms: true), out var films);
        films.Setup(x => x.GetAll()).Returns(new[] { Film(name) }.ToAsyncEnumerable());
        var suggester = mocker.CreateInstance<DiscoveryKindSuggester>();

        // Act
        var hold = await suggester.SuggestAsync(Result(title));

        // Assert
        hold.Should().BeNull();
    }

    [Theory(DisplayName =
        "SuggestAsync matches whole words only, so a film title inside a longer word, a possessive or a compound is not offered (#1938).")]
    [InlineData("Holy Hell", "An Unholy Hellscape")]
    [InlineData("Holy Hell", "Holy Hell's former members speak")]
    [InlineData("Holy Hell", "A Holy Hell-raising week")]
    public async Task flagged_podcast_partial_word_is_not_offered(string name, string title)
    {
        // Arrange
        var mocker = Setup(Holder(carriesFilms: true), out var films);
        films.Setup(x => x.GetAll()).Returns(new[] { Film(name) }.ToAsyncEnumerable());
        var suggester = mocker.CreateInstance<DiscoveryKindSuggester>();

        // Act
        var hold = await suggester.SuggestAsync(Result(title));

        // Assert
        hold.Should().BeNull();
    }

    [Fact(DisplayName =
        "SuggestAsync applies the duration rule to a word match and lists an exact title match first (#1938).")]
    public async Task word_match_keeps_the_duration_rule_and_ranks_after_exact()
    {
        // Arrange
        var mocker = Setup(Holder(carriesFilms: true), out var films);
        var inside = Film("Holy Hell");
        var exact = Film("Holy Hell The Sequel");
        var wrongLength = Film("The Sequel Holy", TimeSpan.FromMinutes(12));
        films.Setup(x => x.GetAll()).Returns(new[] { inside, wrongLength, exact }.ToAsyncEnumerable());
        var suggester = mocker.CreateInstance<DiscoveryKindSuggester>();

        // Act
        var hold = await suggester.SuggestAsync(Result("Holy Hell The Sequel"));

        // Assert
        hold!.Candidates.Select(c => c.Key).Should()
            .Equal(DiscoveryKindKeys.Film(exact.Id), DiscoveryKindKeys.Film(inside.Id));
    }

    [Fact(DisplayName =
        "SuggestAsync does not offer a film the holding podcast was told to keep as podcast, even on an exact title, but still offers its other films (#1938).")]
    public async Task declined_film_is_not_offered_again_to_that_podcast()
    {
        // Arrange
        var declined = Film("Holy Hell");
        var other = Film("Going Clear");
        var holder = Holder(carriesFilms: true);
        holder.DeclinedFilmIds = [declined.Id];
        var mocker = Setup(holder, out var films);
        films.Setup(x => x.GetAll()).Returns(new[] { declined, other }.ToAsyncEnumerable());
        var suggester = mocker.CreateInstance<DiscoveryKindSuggester>();

        // Act
        var exact = await suggester.SuggestAsync(Result("Holy Hell"));
        var stillOffered = await suggester.SuggestAsync(Result("Going Clear"));

        // Assert
        exact.Should().BeNull();
        stillOffered!.Candidates.Should().ContainSingle(c => c.Key == DiscoveryKindKeys.Film(other.Id));
    }

    [Fact(DisplayName =
        "RememberKeptAsPodcastAsync adds the offered catalogue films to the holding podcast and saves it once, so a repeat title stops prompting (#1938).")]
    public async Task keep_as_podcast_is_remembered_on_the_holding_podcast()
    {
        // Arrange
        var film = Film("Holy Hell");
        var holder = Holder(carriesFilms: true);
        var mocker = Setup(holder, out var films);
        films.Setup(x => x.GetAll()).Returns(new[] { film }.ToAsyncEnumerable());
        mocker.GetMock<IPodcastRepository>().Setup(x => x.GetPodcast(holder.Id)).ReturnsAsync(holder);
        var suggester = mocker.CreateInstance<DiscoveryKindSuggester>();

        // Act
        await suggester.RememberKeptAsPodcastAsync(Result("Holy Hell"));
        await suggester.RememberKeptAsPodcastAsync(Result("Holy Hell"));

        // Assert
        holder.DeclinedFilmIds.Should().Equal(film.Id);
        mocker.GetMock<IPodcastRepository>().Verify(x => x.Save(holder), Times.Once);
    }

    [Theory(DisplayName =
        "A result is on a film podcast only when the podcast holding it is flagged carriesFilms, because only then is the curator asked whether it is a film (#2058).")]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(null, false)]
    public async Task film_podcast_is_the_flagged_holder(bool? flag, bool expected)
    {
        // Arrange
        var mocker = Setup(Holder(carriesFilms: flag), out _);
        var suggester = mocker.CreateInstance<DiscoveryKindSuggester>();

        // Act
        var onFilmPodcast = await suggester.IsOnFilmPodcastAsync(Result("Holy Hell"));

        // Assert
        onFilmPodcast.Should().Be(expected);
    }

    [Fact(DisplayName =
        "RememberKeptAsPodcastAsync saves nothing when no catalogue film was offered, because there is no film and podcast pair to remember (#1938).")]
    public async Task keep_as_podcast_without_a_film_offer_saves_nothing()
    {
        // Arrange
        var mocker = Setup(Holder(carriesFilms: true), out _);
        var suggester = mocker.CreateInstance<DiscoveryKindSuggester>();

        // Act
        await suggester.RememberKeptAsPodcastAsync(Result("Holy Hell"));

        // Assert
        mocker.GetMock<IPodcastRepository>().Verify(x => x.Save(It.IsAny<Podcast>()), Times.Never);
    }

    [Fact(DisplayName =
        "SuggestAsync treats a result held only by a removed flagged podcast like an unowned result (the ordinary rules run, TMDB is searched), because a removed podcast is not an owner.")]
    public async Task removed_flagged_podcast_never_offers_a_film()
    {
        // Arrange
        var mocker = Setup(Holder(carriesFilms: true, removed: true), out var films);
        var film = new Film("Manic") { Id = Guid.NewGuid() };
        films.Setup(x => x.GetAll()).Returns(new[] { film }.ToAsyncEnumerable());
        var suggester = mocker.CreateInstance<DiscoveryKindSuggester>();

        // Act
        var hold = await suggester.SuggestAsync(Result("Manic"));

        // Assert
        hold.Should().NotBeNull();
        mocker.GetMock<ITmdbClient>().Verify(
            x => x.SearchMoviesAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact(DisplayName =
        "SuggestAsync offers the exact-title film when the flagged podcast holds the result's YouTube channel only as an additional channel, because the holder lookup covers main and additional channels.")]
    public async Task flagged_podcast_via_additional_youtube_channel_offers_the_film()
    {
        // Arrange
        var flagged = Holder(carriesFilms: true, spotifyId: null);
        flagged.AdditionalYouTubeChannels = [new AdditionalYouTubeChannel { YouTubeChannelId = "UCextra" }];
        var mocker = Setup(flagged, out var films);
        var film = new Film("Manic") { Id = Guid.NewGuid() };
        films.Setup(x => x.GetAll()).Returns(new[] { film }.ToAsyncEnumerable());
        var suggester = mocker.CreateInstance<DiscoveryKindSuggester>();
        var result = Result("Manic");
        result.SpotifyId = null;
        result.YouTubeChannelId = "UCextra";

        // Act
        var hold = await suggester.SuggestAsync(result);

        // Assert
        hold!.Candidates.Should().ContainSingle(c => c.Key == DiscoveryKindKeys.Film(film.Id));
    }

    [Fact(DisplayName =
        "SuggestAsync runs the ordinary rules (TMDB is searched) when a flagged and an unflagged live podcast both hold the result, because every live holder must be flagged.")]
    public async Task flagged_and_unflagged_live_holders_add_no_exact_title_offer()
    {
        // Arrange
        var mocker = Setup(out var films, Holder(carriesFilms: true), Holder(carriesFilms: null));
        var film = new Film("Manic") { Id = Guid.NewGuid() };
        films.Setup(x => x.GetAll()).Returns(new[] { film }.ToAsyncEnumerable());
        var suggester = mocker.CreateInstance<DiscoveryKindSuggester>();

        // Act
        var hold = await suggester.SuggestAsync(Result("Manic"));

        // Assert
        hold.Should().NotBeNull();
        mocker.GetMock<ITmdbClient>().Verify(
            x => x.SearchMoviesAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact(DisplayName =
        "SuggestAsync still offers the exact-title film when a removed unflagged podcast also holds the result alongside a flagged live one, because a removed podcast is not an owner.")]
    public async Task flagged_live_holder_with_removed_unflagged_holder_offers_the_film()
    {
        // Arrange
        var mocker = Setup(
            out var films,
            Holder(carriesFilms: true),
            Holder(carriesFilms: null, removed: true));
        var film = new Film("Manic") { Id = Guid.NewGuid() };
        films.Setup(x => x.GetAll()).Returns(new[] { film }.ToAsyncEnumerable());
        var suggester = mocker.CreateInstance<DiscoveryKindSuggester>();

        // Act
        var hold = await suggester.SuggestAsync(Result("Manic"));

        // Assert
        hold!.Candidates.Should().ContainSingle(c => c.Key == DiscoveryKindKeys.Film(film.Id));
    }

    [Fact(DisplayName =
        "SuggestAsync runs the ordinary rules (TMDB is searched) when the Spotify show belongs to a flagged podcast but the YouTube channel belongs to an unflagged one, because holders are the union across every identifier on the result.")]
    public async Task spotify_holder_flagged_but_channel_holder_unflagged_adds_no_offer()
    {
        // Arrange
        var channelOwner = Holder(carriesFilms: null, spotifyId: null);
        channelOwner.YouTubeChannelId = "UCchannel";
        var mocker = Setup(out var films, Holder(carriesFilms: true), channelOwner);
        var film = new Film("Manic") { Id = Guid.NewGuid() };
        films.Setup(x => x.GetAll()).Returns(new[] { film }.ToAsyncEnumerable());
        var suggester = mocker.CreateInstance<DiscoveryKindSuggester>();
        var result = Result("Manic");
        result.YouTubeChannelId = "UCchannel";

        // Act
        var hold = await suggester.SuggestAsync(result);

        // Assert
        hold.Should().NotBeNull();
        mocker.GetMock<ITmdbClient>().Verify(
            x => x.SearchMoviesAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Once);
    }

    private static Film Film(string name, TimeSpan? length = null) =>
        new(name) { Id = Guid.NewGuid(), Length = length ?? TimeSpan.FromMinutes(90) };

    private static Podcast Holder(bool? carriesFilms, bool removed = false, string? spotifyId = ShowId) =>
        new()
        {
            Id = Guid.NewGuid(),
            Name = "Real Stories",
            SpotifyId = spotifyId ?? string.Empty,
            CarriesFilms = carriesFilms,
            Removed = removed ? true : null
        };

    private static AutoMocker Setup(Podcast holder, out Mock<IFilmRepository> films) =>
        Setup(out films, holder);

    private static AutoMocker Setup(out Mock<IFilmRepository> films, params Podcast[] holders)
    {
        var mocker = new AutoMocker();
        mocker.GetMock<ICatalogueParentLookup>()
            .Setup(x => x.FindByOwner(It.IsAny<EpisodeUrlOwnerIds>()))
            .ReturnsAsync((CatalogueParentMatch?)null);
        mocker.GetMock<IPodcastRepository>()
            .Setup(x => x.GetAllBy(It.IsAny<Expression<Func<Podcast, bool>>>()))
            .Returns((Expression<Func<Podcast, bool>> selector) =>
                holders.Where(selector.Compile()).ToAsyncEnumerable());
        mocker.GetMock<ITmdbClient>()
            .Setup(x => x.SearchMoviesAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Array.Empty<TmdbSearchHit>());
        films = mocker.GetMock<IFilmRepository>();
        films.Setup(x => x.GetAll()).Returns(Array.Empty<Film>().ToAsyncEnumerable());
        mocker.GetMock<ITvShowRepository>().Setup(x => x.GetAll())
            .Returns(Array.Empty<TvShow>().ToAsyncEnumerable());
        mocker.GetMock<INewsOrganisationRepository>().Setup(x => x.GetAll())
            .Returns(Array.Empty<NewsOrganisation>().ToAsyncEnumerable());
        return mocker;
    }

    private static DiscoveryResult Result(string title, TimeSpan? length = null) =>
        new()
        {
            Id = Guid.NewGuid(),
            EpisodeName = title,
            ShowName = "Real Stories",
            Length = length ?? TimeSpan.FromMinutes(88),
            Released = DateTime.UtcNow.AddDays(-3),
            SpotifyId = ShowId,
            Urls = new DiscoveryResultUrls
                { Spotify = new Uri("https://open.spotify.com/episode/7dHYrRwhSzlc0FFaMWfOGs") }
        };
}
