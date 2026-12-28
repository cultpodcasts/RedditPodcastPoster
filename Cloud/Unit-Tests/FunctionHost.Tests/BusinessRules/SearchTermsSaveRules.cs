using Api.Models;
using Api.Services.Catalogue;
using Api.Services.Episodes;
using Api.Services.Podcasts;
using AutoFixture;
using FluentAssertions;
using Moq.AutoMock;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.Films;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.Models.TvShows;
using Xunit;

namespace FunctionHost.Tests.BusinessRules;

/// <summary>
/// Saving search terms trims each comma-separated item and drops empty items (#2252). Saving only empty items behaves as
/// clearing does.
/// </summary>
public class SearchTermsSaveRules
{
    private const string Untidy = "  alpha , ,beta gamma ,  ";
    private const string Tidy = "alpha, beta gamma";
    private const string OnlyEmpty = " , ,  ";

    private readonly Fixture _fixture = new();
    private readonly AutoMocker _mocker = new();

    [Fact(DisplayName = "Terms ending and starting with digits are saved with a comma and a space, so they stay two words.")]
    public void numeric_terms_stay_apart()
    {
        // Arrange
        var episode = new Episode { Id = Guid.NewGuid() };
        var year = _fixture.Create<int>();
        var number = _fixture.Create<int>();

        // Act
        _mocker.CreateInstance<EpisodeChangeApplier>()
            .Apply(episode, new EpisodeChangeRequest { SearchTerms = $"{year} ,{number}" });

        // Assert
        episode.SearchTerms.Should().Be($"{year}, {number}");
    }

    [Theory(DisplayName = "An episode edit saves each search term trimmed; only empty items clear the field.")]
    [InlineData(Untidy, Tidy)]
    [InlineData(OnlyEmpty, "")]
    public void episode_edit_trims(string sent, string saved)
    {
        // Arrange
        var episode = new Episode { Id = Guid.NewGuid(), SearchTerms = _fixture.Create<string>() };

        // Act
        _mocker.CreateInstance<EpisodeChangeApplier>()
            .Apply(episode, new EpisodeChangeRequest { SearchTerms = sent });

        // Assert
        episode.SearchTerms.Should().Be(saved);
    }

    [Theory(DisplayName = "A podcast edit saves each search term trimmed; only empty items clear the field.")]
    [InlineData(Untidy, Tidy)]
    [InlineData(OnlyEmpty, null)]
    public void podcast_edit_trims(string sent, string? saved)
    {
        // Arrange
        var podcast = new Podcast { Id = Guid.NewGuid(), SearchTerms = _fixture.Create<string>() };

        // Act
        _mocker.CreateInstance<PodcastChangeApplier>()
            .Apply(podcast, new PodcastChangeRequest { SearchTerms = sent });

        // Assert
        podcast.SearchTerms.Should().Be(saved);
    }

    [Theory(DisplayName = "A catalogue parent or film edit saves each search term trimmed; only empty items clear the field.")]
    [InlineData(Untidy, Tidy)]
    [InlineData(OnlyEmpty, null)]
    public void publisher_edit_trims(string sent, string? saved)
    {
        // Arrange
        var show = new TvShow { Id = Guid.NewGuid(), SearchTerms = _fixture.Create<string>() };

        // Act
        PublisherChangeApplier.Apply(show, new TvShowChangeRequest { SearchTerms = sent });

        // Assert
        show.SearchTerms.Should().Be(saved);
    }

    [Theory(DisplayName = "A film edit saves each search term trimmed; only empty items clear the field.")]
    [InlineData(Untidy, Tidy)]
    [InlineData(OnlyEmpty, null)]
    public void film_edit_trims(string sent, string? saved)
    {
        // Arrange
        var film = new Film(_fixture.Create<string>()) { SearchTerms = _fixture.Create<string>() };

        // Act
        PublisherChangeApplier.Apply(film, new FilmChangeRequest { SearchTerms = sent });

        // Assert
        film.SearchTerms.Should().Be(saved);
    }

    [Theory(DisplayName = "A TV episode or news report edit saves each search term trimmed; only empty items clear the field.")]
    [InlineData(Untidy, Tidy)]
    [InlineData(OnlyEmpty, null)]
    public void playable_edit_trims(string sent, string? saved)
    {
        // Arrange
        var episode = new TvShowEpisode(_fixture.Create<string>())
        {
            Id = Guid.NewGuid(),
            SearchTerms = _fixture.Create<string>()
        };

        // Act
        PlayableChangeApplier.TryApply(episode, new TvShowEpisodeChangeRequest { SearchTerms = sent }, out _, out _);

        // Assert
        episode.SearchTerms.Should().Be(saved);
    }
}
