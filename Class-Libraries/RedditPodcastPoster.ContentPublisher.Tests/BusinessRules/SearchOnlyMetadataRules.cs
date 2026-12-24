using FluentAssertions;
using RedditPodcastPoster.ContentPublisher.Publishers;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using Xunit;

namespace RedditPodcastPoster.ContentPublisher.Tests.BusinessRules;

public class SearchOnlyMetadataRules
{
    private static readonly Type[] CatalogueRepositories =
    [
        typeof(ITvShowRepository), typeof(ITvShowEpisodeRepository), typeof(IFilmRepository),
        typeof(INewsOrganisationRepository), typeof(INewsShowRepository), typeof(INewsReportRepository)
    ];

    [Fact(DisplayName =
        "Only the homepage and the search suggestions publish TV, film or news data outside search: a publisher " +
        "that reads those repositories, itself or through what it is built from, has to be added here on purpose (#2013).")]
    public void only_allowed_publishers_read_tv_film_or_news()
    {
        // Arrange
        var assembly = typeof(HomepagePublisher).Assembly;
        var publishers = assembly.GetTypes()
            .Where(x => x is {IsClass: true, IsAbstract: false} && x.Name.EndsWith("Publisher", StringComparison.Ordinal))
            .ToArray();

        // Act
        var readers = publishers
            .Where(x => ReadsCatalogue(x, assembly, []))
            .Select(x => x.Name);

        // Assert
        readers.Should().BeEquivalentTo(
            [nameof(HomepagePublisher), nameof(TimedHomepagePublisher), nameof(SearchSuggestionsPublisher)]);
    }

    private static bool ReadsCatalogue(Type type, System.Reflection.Assembly assembly, HashSet<Type> seen) =>
        seen.Add(type) &&
        type.GetConstructors()
            .SelectMany(x => x.GetParameters())
            .SelectMany(x => Flatten(x.ParameterType))
            .Any(dependency =>
                CatalogueRepositories.Contains(dependency) ||
                (dependency.Assembly == assembly &&
                 assembly.GetTypes()
                     .Where(x => x is {IsClass: true, IsAbstract: false} && dependency.IsAssignableFrom(x))
                     .Any(x => ReadsCatalogue(x, assembly, seen))));

    private static IEnumerable<Type> Flatten(Type type) =>
        type.IsGenericType ? type.GetGenericArguments().SelectMany(Flatten).Prepend(type) : [type];
}
