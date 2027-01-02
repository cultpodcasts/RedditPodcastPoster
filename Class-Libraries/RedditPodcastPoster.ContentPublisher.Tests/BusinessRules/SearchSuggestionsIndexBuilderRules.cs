using System.Linq.Expressions;
using System.Text.Json;
using AutoFixture;
using FluentAssertions;
using Moq;
using Moq.AutoMock;
using RedditPodcastPoster.ContentPublisher.Builders;
using RedditPodcastPoster.ContentPublisher.Models;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.Films;
using RedditPodcastPoster.Models.News;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.Models.Subjects;
using RedditPodcastPoster.Models.TvShows;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;

namespace RedditPodcastPoster.ContentPublisher.Tests.BusinessRules;

public class SearchSuggestionsIndexBuilderRules
{
    private readonly Fixture _fixture = new();
    private readonly AutoMocker _mocker = new();
    private Subject[] _subjects = [];
    private Podcast[] _podcasts = [];
    private TvShow[] _tvShows = [];
    private NewsOrganisation[] _newsOrganisations = [];
    private Film[] _films = [];
    private Episode[] _episodes = [];

    public SearchSuggestionsIndexBuilderRules()
    {
        _mocker.Setup<ISubjectRepository, IAsyncEnumerable<Subject>>(r => r.GetAll())
            .Returns(() => _subjects.ToAsyncEnumerable());
        _mocker.Setup<IAllPodcastRepository, IAsyncEnumerable<PodcastBase>>(r => r.GetAll())
            .Returns(() => _podcasts.Cast<PodcastBase>().ToAsyncEnumerable());
        _mocker.Setup<ITvShowRepository, IAsyncEnumerable<TvShow>>(r => r.GetAll())
            .Returns(() => _tvShows.ToAsyncEnumerable());
        _mocker.Setup<INewsOrganisationRepository, IAsyncEnumerable<NewsOrganisation>>(r => r.GetAll())
            .Returns(() => _newsOrganisations.ToAsyncEnumerable());
        _mocker.Setup<IFilmRepository, IAsyncEnumerable<Film>>(r => r.GetAll())
            .Returns(() => _films.ToAsyncEnumerable());
        _mocker.GetMock<IEpisodeRepository>()
            .Setup(r => r.GetAllBy(
                It.IsAny<Expression<Func<Episode, bool>>>(),
                It.IsAny<Expression<Func<Episode, SearchSuggestionEpisodeRow>>>()))
            .Returns((Expression<Func<Episode, bool>> selector,
                    Expression<Func<Episode, SearchSuggestionEpisodeRow>> projection) =>
                _episodes.Where(selector.Compile()).Select(projection.Compile()).ToAsyncEnumerable());
    }

    private string CreateName() => $"Name {_fixture.Create<string>()}";

    [Fact(DisplayName =
        "Search suggestions index: when a subject has a name and aliases, then the flat index includes a primary-name row and one row per alias with searchText lowercased, because typeahead matches pre-normalized text.")]
    public void subject_name_and_aliases_emit_flat_rows()
    {
        // Arrange
        var subject = new Subject("Primary Topic") { Aliases = ["PT", "Primary Alias"] };
        var generatedAt = DateTime.UtcNow;

        // Act
        var corpus = SearchSuggestionsIndexBuilder.Build([subject], [], [], [], [], generatedAt);

        // Assert
        corpus.GeneratedAtUtc.Should().Be(generatedAt);
        corpus.Entries.Should().BeEquivalentTo(
        [
            new { Type = "subject", Canonical = "Primary Topic", SearchText = "primary alias", Alias = (string?)"Primary Alias" },
            new { Type = "subject", Canonical = "Primary Topic", SearchText = "primary topic", Alias = (string?)null },
            new { Type = "subject", Canonical = "Primary Topic", SearchText = "pt", Alias = (string?)"PT" }
        ], options => options.WithStrictOrdering());
    }

    [Fact(DisplayName =
        "Search suggestions index: when a subject has associatedSubjects, then those names are not indexed, because associated subjects are excluded from typeahead.")]
    public void associated_subjects_are_excluded()
    {
        // Arrange
        var subject = new Subject("Primary Topic")
        {
            Aliases = ["PT"],
            AssociatedSubjects = ["Related Topic"]
        };

        // Act
        var corpus = SearchSuggestionsIndexBuilder.Build([subject], [], [], [], []);

        // Assert
        corpus.Entries.Should().NotContain(e =>
            e.SearchText == "related topic" || e.Canonical == "Related Topic");
        corpus.Entries.Should().ContainSingle(e => e.SearchText == "primary topic");
        corpus.Entries.Should().ContainSingle(e => e.SearchText == "pt");
    }

    [Fact(DisplayName =
        "Search suggestions index: when a podcast is not removed, then its name is indexed as a podcast row with lowercased searchText.")]
    public void active_podcast_name_is_indexed()
    {
        // Arrange
        var podcast = new Podcast { Name = "Example Show" };

        // Act
        var corpus = SearchSuggestionsIndexBuilder.Build([], [podcast], [], [], []);

        // Assert
        corpus.Entries.Should().ContainSingle()
            .Which.Should().BeEquivalentTo(new
            {
                Type = "podcast",
                Canonical = "Example Show",
                SearchText = "example show",
                Alias = (string?)null
            });
    }

    [Fact(DisplayName =
        "Search suggestions index: when a podcast is marked removed, then it is omitted from the index, because removed shows must not appear in typeahead.")]
    public void removed_podcast_is_omitted()
    {
        // Arrange
        var active = new Podcast { Name = "Active Show" };
        var removed = new Podcast { Name = "Retired Show", Removed = true };

        // Act
        var corpus = SearchSuggestionsIndexBuilder.Build([], [active, removed], [], [], []);

        // Assert
        corpus.Entries.Should().ContainSingle()
            .Which.Canonical.Should().Be("Active Show");
    }

    [Fact(DisplayName =
        "Search suggestions index: when duplicate type+canonical+searchText rows would be emitted, then only one row is kept, because the match key must be unique.")]
    public void duplicate_match_keys_are_deduped()
    {
        // Arrange
        var subject = new Subject("Primary Topic") { Aliases = ["Primary Topic", " primary topic "] };

        // Act
        var corpus = SearchSuggestionsIndexBuilder.Build([subject], [], [], [], []);

        // Assert
        corpus.Entries.Should().ContainSingle(e => e.Type == "subject" && e.SearchText == "primary topic");
    }

    [Fact(DisplayName =
        "Search suggestions index: when a TV show is not removed, then its name is indexed as a tvShow row with no id, and a removed TV show is omitted, because the website links TV shows by name to /tv/{name}.")]
    public void active_tv_show_is_indexed_and_removed_is_omitted()
    {
        // Arrange
        var active = new TvShow(CreateName());
        var removed = new TvShow(CreateName()) { Removed = true };

        // Act
        var corpus = SearchSuggestionsIndexBuilder.Build([], [], [active, removed], [], []);

        // Assert
        corpus.Entries.Should().ContainSingle()
            .Which.Should().BeEquivalentTo(new
            {
                Type = "tvShow",
                Canonical = active.Name,
                SearchText = active.Name.ToLowerInvariant(),
                Alias = (string?)null,
                Id = (string?)null
            });
    }

    [Fact(DisplayName =
        "Search suggestions index: when a news organisation is not removed, then its name is indexed as a newsOrganisation row with no id, and a removed one is omitted, because the website links news outlets by name to /news/{name}.")]
    public void active_news_organisation_is_indexed_and_removed_is_omitted()
    {
        // Arrange
        var active = new NewsOrganisation(CreateName());
        var removed = new NewsOrganisation(CreateName()) { Removed = true };

        // Act
        var corpus = SearchSuggestionsIndexBuilder.Build([], [], [], [active, removed], []);

        // Assert
        corpus.Entries.Should().ContainSingle()
            .Which.Should().BeEquivalentTo(new
            {
                Type = "newsOrganisation",
                Canonical = active.Name,
                SearchText = active.Name.ToLowerInvariant(),
                Alias = (string?)null,
                Id = (string?)null
            });
    }

    [Fact(DisplayName =
        "Search suggestions index: when a film is not removed, then it is indexed as a film row carrying the film id, and a removed film is omitted, because the website links films to /film/{name}/{shortId}.")]
    public void active_film_is_indexed_with_id_and_removed_is_omitted()
    {
        // Arrange
        var active = new Film(CreateName());
        var removed = new Film(CreateName()) { Removed = true };

        // Act
        var corpus = SearchSuggestionsIndexBuilder.Build([], [], [], [], [active, removed]);

        // Assert
        corpus.Entries.Should().ContainSingle()
            .Which.Should().BeEquivalentTo(new
            {
                Type = "film",
                Canonical = active.Name,
                SearchText = active.Name.ToLowerInvariant(),
                Alias = (string?)null,
                Id = active.Id.ToString()
            });
    }

    [Fact(DisplayName =
        "Search suggestions index: when a film is ignored but not removed, then it is still suggested, because ignored keeps a film off the home page and social posts but search still shows it.")]
    public void ignored_film_is_suggested()
    {
        // Arrange
        var ignored = new Film(CreateName()) { Ignored = true };

        // Act
        var corpus = SearchSuggestionsIndexBuilder.Build([], [], [], [], [ignored]);

        // Assert
        corpus.Entries.Should().ContainSingle(e => e.Type == "film" && e.Id == ignored.Id.ToString());
    }

    [Fact(DisplayName =
        "Search suggestions index: when every episode of a podcast has moved away, is removed, has a removed parent or is held for approval, then the podcast is not suggested, because its page shows nothing.")]
    public async Task podcast_without_a_visible_episode_is_not_suggested()
    {
        // Arrange
        var shown = new Podcast { Id = Guid.NewGuid(), Name = CreateName() };
        var moved = new Podcast { Id = Guid.NewGuid(), Name = CreateName() };
        var hidden = new Podcast { Id = Guid.NewGuid(), Name = CreateName() };
        _podcasts = [shown, moved, hidden];
        _episodes =
        [
            new Episode { PodcastId = shown.Id, Ignored = true },
            new Episode { PodcastId = hidden.Id, Removed = true },
            new Episode { PodcastId = hidden.Id, ParentRemoved = true },
            new Episode { PodcastId = hidden.Id, ApprovalStatus = ApprovalStatus.AwaitingApproval }
        ];
        var sut = _mocker.CreateInstance<SearchSuggestionsIndexBuilder>();

        // Act
        var corpus = await sut.BuildAsync();

        // Assert
        corpus.Entries.Should().ContainSingle()
            .Which.Canonical.Should().Be(shown.Name);
    }

    [Fact(DisplayName =
        "Search suggestions index: when a film has an IMDb id and a TMDB id, then those ids are indexed as extra film rows with the same film id and alias set to the id, because move-to-film and typeahead match a pasted IMDb or TMDB id (#1534).")]
    public void film_imdb_and_tmdb_ids_are_indexed_as_extra_rows()
    {
        // Arrange
        var name = CreateName();
        var imdbId = $"tt{_fixture.Create<int>() % 10_000_000:D7}";
        var tmdbId = Math.Abs(_fixture.Create<int>() % 1_000_000) + 1;
        var film = new Film(name) { ImdbId = imdbId, TmdbId = tmdbId };

        // Act
        var corpus = SearchSuggestionsIndexBuilder.Build([], [], [], [], [film]);

        // Assert
        corpus.Entries.Should().BeEquivalentTo(
        [
            new
            {
                Type = "film",
                Canonical = name,
                SearchText = name.ToLowerInvariant(),
                Alias = (string?)null,
                Id = film.Id.ToString()
            },
            new
            {
                Type = "film",
                Canonical = name,
                SearchText = imdbId.ToLowerInvariant(),
                Alias = (string?)imdbId,
                Id = film.Id.ToString()
            },
            new
            {
                Type = "film",
                Canonical = name,
                SearchText = tmdbId.ToString(),
                Alias = (string?)tmdbId.ToString(),
                Id = film.Id.ToString()
            }
        ]);
    }

    [Fact(DisplayName =
        "Search suggestions index: when a film has neither an IMDb id nor a TMDB id, then only the name row is indexed, because matching still works by title and film id alone (#1534).")]
    public void film_without_external_ids_keeps_name_row_only()
    {
        // Arrange
        var film = new Film(CreateName()) { ImdbId = null, TmdbId = null };

        // Act
        var corpus = SearchSuggestionsIndexBuilder.Build([], [], [], [], [film]);

        // Assert
        corpus.Entries.Should().ContainSingle()
            .Which.Should().BeEquivalentTo(new
            {
                Type = "film",
                Canonical = film.Name,
                SearchText = film.Name.ToLowerInvariant(),
                Alias = (string?)null,
                Id = film.Id.ToString()
            });
    }

    [Fact(DisplayName =
        "Search suggestions index: when a film's TMDB id is zero or negative, then no TMDB search row is emitted, because those values are not a real TMDB id.")]
    public void film_non_positive_tmdb_id_is_not_indexed()
    {
        // Arrange
        var zero = new Film(CreateName()) { TmdbId = 0 };
        var negative = new Film(CreateName()) { TmdbId = -1 };

        // Act
        var corpus = SearchSuggestionsIndexBuilder.Build([], [], [], [], [zero, negative]);

        // Assert
        corpus.Entries.Should().HaveCount(2);
        corpus.Entries.Should().OnlyContain(e => e.Alias == null && e.SearchText == e.Canonical.ToLowerInvariant());
    }

    [Fact(DisplayName =
        "Search suggestions index: when two films share a name, then both are indexed with their own id, because film names can repeat and the match key includes the film id.")]
    public void same_name_films_are_not_collapsed()
    {
        // Arrange
        var name = CreateName();
        var first = new Film(name);
        var second = new Film(name);

        // Act
        var corpus = SearchSuggestionsIndexBuilder.Build([], [], [], [], [first, second]);

        // Assert
        corpus.Entries.Should().HaveCount(2);
        corpus.Entries.Select(e => e.Id).Should().BeEquivalentTo([first.Id.ToString(), second.Id.ToString()]);
        corpus.Entries.Should().OnlyContain(e => e.Type == "film" && e.Canonical == name);
    }

    [Fact(DisplayName =
        "Search suggestions index: when the same name is a podcast, a TV show, a news organisation and a film, then each kind keeps its own row, because the type is part of the match key.")]
    public void same_name_across_kinds_keeps_one_row_per_kind()
    {
        // Arrange
        var name = CreateName();
        var film = new Film(name);

        // Act
        var corpus = SearchSuggestionsIndexBuilder.Build(
            [], [new Podcast { Name = name }], [new TvShow(name)], [new NewsOrganisation(name)], [film]);

        // Assert
        corpus.Entries.Select(e => e.Type).Should().BeEquivalentTo(["film", "newsOrganisation", "podcast", "tvShow"],
            options => options.WithStrictOrdering());
    }

    [Fact(DisplayName =
        "Search suggestions index: when an entry is serialized, then id is written for film rows and left out for rows without one, because older clients and other kinds never need it.")]
    public void id_is_omitted_from_json_when_null()
    {
        // Arrange
        var film = new Film(CreateName());
        var tvShow = new TvShow(CreateName());
        var corpus = SearchSuggestionsIndexBuilder.Build([], [], [tvShow], [], [film]);

        // Act
        var filmJson = JsonSerializer.Serialize(corpus.Entries.Single(e => e.Type == "film"));
        var tvJson = JsonSerializer.Serialize(corpus.Entries.Single(e => e.Type == "tvShow"));

        // Assert
        filmJson.Should().Contain($"\"id\":\"{film.Id}\"");
        tvJson.Should().NotContain("\"id\"");
    }

    [Fact(DisplayName =
        "Search suggestions index: when the index is built from the repositories, then subjects, podcasts, TV shows, news organisations and films are all read, because every kind belongs in typeahead.")]
    public async Task build_async_reads_every_kind_from_its_repository()
    {
        // Arrange
        _subjects = [new Subject(CreateName())];
        _podcasts = [new Podcast { Name = CreateName() }];
        _tvShows = [new TvShow(CreateName())];
        _newsOrganisations = [new NewsOrganisation(CreateName())];
        _films = [new Film(CreateName())];
        _episodes = [new Episode { PodcastId = _podcasts[0].Id }];
        var sut = _mocker.CreateInstance<SearchSuggestionsIndexBuilder>();

        // Act
        var corpus = await sut.BuildAsync();

        // Assert
        corpus.Entries.Select(e => e.Type).Should().BeEquivalentTo(
            ["subject", "podcast", "tvShow", "newsOrganisation", "film"]);
        corpus.Entries.Single(e => e.Type == "film").Id.Should().Be(_films[0].Id.ToString());
    }
}
