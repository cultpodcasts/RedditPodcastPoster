using System.Reflection;
using FluentAssertions;
using RedditPodcastPoster.Persistence.Configuration;

namespace CosmosDbDownloader.Tests.BusinessRules;

/// <summary>
/// #1765: every durable Cosmos container is downloadable; transitory ones are excluded and listed with a reason.
/// Driven by the configured container names (the <c>*Container</c> properties of <see cref="CosmosDbSettings"/>),
/// so a newly configured container that is neither downloadable nor excluded fails here.
/// </summary>
public class DurableContainerBackupRules
{
    private static IReadOnlyList<string> ConfiguredContainerSettings() =>
        typeof(CosmosDbSettings)
            .GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.PropertyType == typeof(string) && p.Name.EndsWith("Container", StringComparison.Ordinal))
            .Select(p => p.Name)
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToList();

    [Fact(DisplayName =
        "Cosmos dump: when a container is configured in CosmosDbSettings, then it is either downloadable or on the " +
        "excluded list, because a durable container that is silently missing from backups is data-loss risk.")]
    public void every_configured_container_is_downloadable_or_excluded()
    {
        // Arrange
        var configured = ConfiguredContainerSettings();

        // Act
        var uncovered = configured
            .Where(name =>
                !CosmosContainerBackupCatalogue.Downloadable.ContainsKey(name) &&
                !CosmosContainerBackupCatalogue.Excluded.ContainsKey(name))
            .ToList();

        // Assert
        uncovered.Should().BeEmpty(
            "add each new container to CosmosContainerBackupCatalogue as downloadable (with a DownloadX method) " +
            "or excluded with a reason");
    }

    [Fact(DisplayName =
        "Cosmos dump: when the backup catalogue names a container, then CosmosDbSettings still configures it, " +
        "because a stale entry would hide a rename or removal.")]
    public void catalogue_names_only_configured_containers()
    {
        // Arrange
        var configured = ConfiguredContainerSettings();

        // Act
        var stale = CosmosContainerBackupCatalogue.Downloadable.Keys
            .Concat(CosmosContainerBackupCatalogue.Excluded.Keys)
            .Where(name => !configured.Contains(name))
            .ToList();

        // Assert
        stale.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "Cosmos dump: when a container is downloadable, then it is not also excluded, " +
        "because a container is either backed up or deliberately left out.")]
    public void a_container_is_not_both_downloadable_and_excluded()
    {
        // Arrange
        var downloadable = CosmosContainerBackupCatalogue.Downloadable.Keys;

        // Act
        var both = downloadable.Intersect(CosmosContainerBackupCatalogue.Excluded.Keys).ToList();

        // Assert
        both.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "Cosmos dump: when a container is excluded, then the list states a reason, " +
        "because every exclusion must be justified in code and docs.")]
    public void every_exclusion_has_a_reason()
    {
        // Arrange
        var excluded = CosmosContainerBackupCatalogue.Excluded;

        // Act
        var withoutReason = excluded.Where(e => string.IsNullOrWhiteSpace(e.Value)).Select(e => e.Key).ToList();

        // Assert
        excluded.Should().NotBeEmpty();
        withoutReason.Should().BeEmpty();
    }

    [Fact(DisplayName =
        "Cosmos dump: when a container is downloadable, then it maps to a real downloader name and every downloader " +
        "name is backed by exactly one configured container, because --only / --skip must match the catalogue.")]
    public void downloadable_containers_match_the_downloader_catalog_one_to_one()
    {
        // Arrange
        var mapped = CosmosContainerBackupCatalogue.Downloadable.Values.ToList();

        // Act
        var unknown = mapped.Except(DownloadContainerSelection.AllNames).ToList();

        // Assert
        unknown.Should().BeEmpty();
        mapped.Should().OnlyHaveUniqueItems();
        mapped.Should().BeEquivalentTo(DownloadContainerSelection.AllNames);
    }

    [Theory(DisplayName =
        "Cosmos dump: when a durable container added in #1765 is named by canonical name or alias, then only that " +
        "container is selected, because it is a single container with no family.")]
    [InlineData("newsshows", "newsshows")]
    [InlineData("newsshow", "newsshows")]
    [InlineData("news-shows", "newsshows")]
    [InlineData("filekeyclaims", "filekeyclaims")]
    [InlineData("filekeyclaim", "filekeyclaims")]
    [InlineData("file-key-claims", "filekeyclaims")]
    [InlineData("discoverysubmissions", "discoverysubmissions")]
    [InlineData("discoverysubmission", "discoverysubmissions")]
    [InlineData("discovery-submissions", "discoverysubmissions")]
    public void new_container_names_and_aliases_select_one_container(string name, string expected)
    {
        // Arrange
        var request = new CosmosDbDownloaderRequest { Only = [name] };

        // Act
        var selection = DownloadContainerSelection.FromRequest(request);

        // Assert
        selection.EnabledNames.Should().Equal(expected);
    }

    [Fact(DisplayName =
        "Cosmos dump: when no --only or --skip is set, then newsshows, filekeyclaims and discoverysubmissions are " +
        "selected, because every durable container is backed up by default.")]
    public void default_selection_includes_the_new_durable_containers()
    {
        // Arrange
        var request = new CosmosDbDownloaderRequest();

        // Act
        var selection = DownloadContainerSelection.FromRequest(request);

        // Assert
        selection.NewsShows.Should().BeTrue();
        selection.FileKeyClaims.Should().BeTrue();
        selection.DiscoverySubmissions.Should().BeTrue();
    }

    [Fact(DisplayName =
        "Cosmos dump: when --skip names filekeyclaims, then every other container is still selected, " +
        "because an operator can leave out the large claims container.")]
    public void skip_filekeyclaims_keeps_the_rest()
    {
        // Arrange
        var request = new CosmosDbDownloaderRequest { Skip = ["filekeyclaims"] };

        // Act
        var selection = DownloadContainerSelection.FromRequest(request);

        // Assert
        selection.FileKeyClaims.Should().BeFalse();
        selection.EnabledNames.Should().HaveCount(DownloadContainerSelection.AllNames.Count - 1);
    }
}
