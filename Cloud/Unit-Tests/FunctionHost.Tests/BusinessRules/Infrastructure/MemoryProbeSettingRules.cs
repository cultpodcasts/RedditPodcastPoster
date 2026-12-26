using System.Text.RegularExpressions;
using FluentAssertions;
using Xunit;

namespace FunctionHost.Tests.BusinessRules.Infrastructure;

public class MemoryProbeSettingRules
{
    private const string ApiOverride = "apiMemoryProbe";

    [Fact(DisplayName =
        "The memory probe is on for the Api function app: its override follows the core settings in the Api union, " +
        "so the core 'false' cannot win (#1949).")]
    public void api_app_enables_the_memory_probe()
    {
        // Arrange
        var bicep = ReadRepoFile("Infrastructure", "functions.bicep");

        // Act
        var apiMembers = UnionMembers(bicep, "apiSettings");

        // Assert
        bicep.Should().MatchRegex($@"var {ApiOverride}\s*=\s*\{{\s*memoryProbe__Enabled: 'true'\s*\}}");
        apiMembers.Should().Contain("coreSettings").And.Contain(ApiOverride);
        apiMembers.IndexOf(ApiOverride).Should().BeGreaterThan(apiMembers.IndexOf("coreSettings"));
    }

    [Theory(DisplayName =
        "The memory probe stays off for the discovery and indexer function apps, which only take the core 'false' " +
        "(#1949).")]
    [InlineData("discoverySettings")]
    [InlineData("indexerSettings")]
    public void other_apps_keep_the_memory_probe_off(string settings)
    {
        // Arrange
        var bicep = ReadRepoFile("Infrastructure", "functions.bicep");

        // Act
        var members = UnionMembers(bicep, settings);

        // Assert
        bicep.Should().MatchRegex(@"var memoryProbe\s*=\s*\{\s*memoryProbe__Enabled: 'false'\s*\}");
        members.Should().Contain("coreSettings").And.NotContain(ApiOverride);
        Regex.Matches(bicep, "memoryProbe__Enabled: 'true'").Should().ContainSingle();
    }

    [Fact(DisplayName =
        "The interim telemetry script leaves the memory probe on for the Api app and off for the others, so running " +
        "it does not end a collection (#1949).")]
    public void interim_script_matches_bicep()
    {
        // Arrange
        var script = ReadRepoFile("scripts", "apply-telemetry-app-settings.ps1");

        // Act
        var perApp = Regex.IsMatch(script,
            @"\$memoryProbeEnabled\s*=\s*if \(\$app -like 'api-\*'\) \{ 'true' \} else \{ 'false' \}");

        // Assert
        perApp.Should().BeTrue();
        script.Should().Contain("\"memoryProbe__Enabled=$memoryProbeEnabled\"");
        script.Should().NotContain("'memoryProbe__Enabled=false'");
    }

    private static List<string> UnionMembers(string bicep, string variable)
    {
        var union = Regex.Match(bicep, $@"var {variable}\s*=\s*union\(([^)]*)\)");
        union.Success.Should().BeTrue($"{variable} is a union in functions.bicep");
        return union.Groups[1].Value
            .Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .ToList();
    }

    private static string ReadRepoFile(params string[] path)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null && !File.Exists(Path.Combine(directory.FullName, "RedditPodcastPoster.slnx")))
        {
            directory = directory.Parent;
        }

        var root = directory?.FullName ?? throw new InvalidOperationException("RedditPodcastPoster.slnx not found.");
        return File.ReadAllText(Path.Combine([root, .. path]));
    }
}
