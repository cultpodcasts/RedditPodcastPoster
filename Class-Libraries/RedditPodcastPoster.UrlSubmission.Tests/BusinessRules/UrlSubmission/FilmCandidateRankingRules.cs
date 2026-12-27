using FluentAssertions;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Models.Films;
using RedditPodcastPoster.UrlSubmission.Services;
using Xunit;

namespace RedditPodcastPoster.UrlSubmission.Tests.BusinessRules.UrlSubmission;

/// <summary>#2058: a curator finds the existing film for an episode before creating a new one.</summary>
public class FilmCandidateRankingRules
{
    private static readonly TimeSpan NinetyMinutes = TimeSpan.FromMinutes(90);

    private static Film Film(string name, TimeSpan? length = null, int? year = null, string description = "") =>
        new(name)
        {
            Id = Guid.NewGuid(),
            Length = length ?? NinetyMinutes,
            Release = year is { } y ? CatalogueRelease.FromYear(y) : null,
            Description = description
        };

    private static FilmSearchSubject Episode(
        string title,
        string description = "",
        TimeSpan? length = null,
        int? releaseYear = 2024,
        params string[] subjects) =>
        new(title, description, subjects, length ?? NinetyMinutes, releaseYear);

    [Fact(DisplayName = "With nothing typed, the episode's title finds the film, including a one-word film.")]
    public void searches_with_the_episode_title()
    {
        // Arrange
        var manic = Film("Manic");

        // Act
        var ranked = FilmCandidateRanker.Rank(
            Episode("Manic | Real Stories"), null, [manic, Film("Holy Hell")]);

        // Assert
        ranked.Should().ContainSingle().Which.Film.Should().BeSameAs(manic);
    }

    [Fact(DisplayName = "A film with the episode's title and runtime is strong and listed first.")]
    public void exact_title_and_runtime_is_strong()
    {
        // Arrange
        var exact = Film("Holy Hell");
        var partial = Film("Holy Smoke");

        // Act
        var ranked = FilmCandidateRanker.Rank(Episode("Holy Hell"), null, [partial, exact]);

        // Assert
        ranked.Select(x => x.Film).Should().Equal(exact, partial);
        ranked.Select(x => x.Strength).Should().Equal(FilmCandidateStrength.Strong, FilmCandidateStrength.Weak);
    }

    [Fact(DisplayName = "A same-titled film with a different runtime is labelled weak.")]
    public void different_runtime_is_weak()
    {
        // Arrange
        var film = Film("Holy Hell", TimeSpan.FromMinutes(20));

        // Act
        var ranked = FilmCandidateRanker.Rank(Episode("Holy Hell"), null, [film]);

        // Assert
        ranked.Should().ContainSingle().Which.Strength.Should().Be(FilmCandidateStrength.Weak);
    }

    [Fact(DisplayName = "A film released after the episode is labelled weak.")]
    public void film_newer_than_the_episode_is_weak()
    {
        // Arrange
        var film = Film("Holy Hell", year: 2025);

        // Act
        var ranked = FilmCandidateRanker.Rank(Episode("Holy Hell", releaseYear: 2024), null, [film]);

        // Assert
        ranked.Should().ContainSingle().Which.Strength.Should().Be(FilmCandidateStrength.Weak);
    }

    [Fact(DisplayName = "A word that many films use counts for less than a word only one film uses.")]
    public void topic_words_count_for_little()
    {
        // Arrange
        var distinctive = Film("Scientology Volcano");
        var films = Enumerable.Range(1, 6).Select(x => Film($"Scientology Part{x}")).Append(distinctive);

        // Act
        var ranked = FilmCandidateRanker.Rank(Episode("Inside Scientology: the volcano"), null, films);

        // Assert
        ranked.Should().HaveCount(7);
        ranked[0].Film.Should().BeSameAs(distinctive);
    }

    [Fact(DisplayName = "Among films sharing only a topic word, the closest runtime and shared subjects come first.")]
    public void runtime_and_subjects_order_equal_titles()
    {
        // Arrange
        var closest = Film("Scientology Story", NinetyMinutes);
        closest.Subjects = ["Scientology"];
        var close = Film("Scientology Secrets", NinetyMinutes);
        var far = Film("Scientology Files", TimeSpan.FromMinutes(10));

        // Act
        var ranked = FilmCandidateRanker.Rank(
            Episode("Scientology", subjects: "Scientology"), null, [far, close, closest]);

        // Assert
        ranked.Select(x => x.Film).Should().Equal(closest, close, far);
    }

    [Fact(DisplayName = "A film known by another title is found by that title.")]
    public void alternative_title_is_searched()
    {
        // Arrange
        var film = Film("Sekten");
        film.AlternativeTitles = ["The Family"];

        // Act
        var ranked = FilmCandidateRanker.Rank(Episode("anything"), "the family", [film]);

        // Assert
        ranked.Should().ContainSingle().Which.Strength.Should().Be(FilmCandidateStrength.Strong);
    }

    [Fact(DisplayName = "A film whose description shares rare words with the episode's is offered.")]
    public void shared_distinctive_description_words_are_offered()
    {
        // Arrange
        var film = Film("The Retreat", description: "A commune in Rajneeshpuram, Oregon.");

        // Act
        var ranked = FilmCandidateRanker.Rank(
            Episode("Episode 12", "Life at Rajneeshpuram in Oregon"), null, [film]);

        // Assert
        ranked.Should().ContainSingle().Which.Strength.Should().Be(FilmCandidateStrength.Weak);
    }

    [Theory(DisplayName = "A pasted film, IMDb or TMDB id or page finds that film alone, whatever the episode is.")]
    [InlineData("{film-id}")]
    [InlineData("tt1234567")]
    [InlineData("https://www.imdb.com/title/tt1234567/")]
    [InlineData("https://www.themoviedb.org/movie/4321-manic")]
    [InlineData("4321")]
    public void pasted_id_finds_the_film(string query)
    {
        // Arrange
        var film = Film("Manic");
        query = query.Replace("{film-id}", film.Id.ToString());
        film.ImdbId = "tt1234567";
        film.TmdbId = 4321;

        // Act
        var ranked = FilmCandidateRanker.Rank(Episode("Other"), query, [film, Film("Other")]);

        // Assert
        ranked.Should().ContainSingle().Which.Strength.Should().Be(FilmCandidateStrength.Id);
    }

    [Fact(DisplayName = "A removed film is never offered.")]
    public void removed_film_is_not_offered()
    {
        // Arrange
        var film = Film("Manic");
        film.Removed = true;

        // Act
        var ranked = FilmCandidateRanker.Rank(Episode("Manic"), null, [film]);

        // Assert
        ranked.Should().BeEmpty();
    }
}
