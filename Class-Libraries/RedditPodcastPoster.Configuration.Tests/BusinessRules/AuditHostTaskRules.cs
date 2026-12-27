using FluentAssertions;
using RedditPodcastPoster.Persistence.Abstractions.Auditing;

namespace RedditPodcastPoster.Configuration.Tests.BusinessRules;

/// <summary>Every known host writes under a task name (#1937, decision D5).</summary>
public class AuditHostTaskRules
{
    [Fact(DisplayName = "Every console app in the repository has an audit task name of its own.")]
    public void every_console_has_a_task()
    {
        // Arrange
        var consoles = ConsoleAppSources.ProjectDirectories().Select(x => Path.GetFileName(x)).ToList();

        // Act
        var tasks = consoles.ToDictionary(x => x, AuditTaskNames.ForHost);

        // Assert
        consoles.Should().NotBeEmpty();
        tasks.Where(x => x.Value is null).Should().BeEmpty("add the console to AuditTaskNames");
        tasks.Values.Should().OnlyHaveUniqueItems();
    }
}
