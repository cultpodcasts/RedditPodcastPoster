using System.Reflection;
using System.Text.RegularExpressions;
using Api.Models;
using FluentAssertions;
using Xunit;

namespace FunctionHost.Tests.BusinessRules.Infrastructure;

public class QueueTriggerDeclarationRules
{
    private static readonly Regex TriggerPattern =
        new(@"\[QueueTrigger\(\s*(\w+)\.(\w+)", RegexOptions.Compiled);

    [Fact(DisplayName =
        "Every queue named by a [QueueTrigger] in Cloud/Api/Functions is declared in Infrastructure/functions.bicep, " +
        "because the scale controller queries the queue on every host start and an undeclared queue logs " +
        "'Error querying for queue scale status' until the first enqueue (#1854).")]
    public void every_queue_trigger_queue_is_declared_in_bicep()
    {
        // Arrange
        var root = FindRepoRoot();
        var bicep = File.ReadAllText(Path.Combine(root, "Infrastructure", "functions.bicep"));
        var apiTypes = typeof(DiscoverySubmissionApplyQueueMessage).Assembly.GetTypes();
        var queues = new HashSet<string>();
        foreach (var file in Directory.GetFiles(Path.Combine(root, "Cloud", "Api", "Functions"), "*.cs"))
        {
            foreach (Match match in TriggerPattern.Matches(File.ReadAllText(file)))
            {
                var type = apiTypes.Single(t => t.Name == match.Groups[1].Value);
                var field = type.GetField(match.Groups[2].Value, BindingFlags.Public | BindingFlags.Static)!;
                queues.Add((string)field.GetRawConstantValue()!);
            }
        }

        // Act
        var undeclared = queues.Where(q => !bicep.Contains($"name: '{q}'")).ToList();

        // Assert
        queues.Should().NotBeEmpty();
        undeclared.Should().BeEmpty("each [QueueTrigger] queue must be declared in functions.bicep");
    }

    [Fact(DisplayName =
        "The backlog-confirm, kind-transfer and discovery-apply queues and their -poison queues are declared in " +
        "Infrastructure/functions.bicep, because the host names poison queues '<queue>-poison' (#1854).")]
    public void known_queues_and_poison_queues_are_declared()
    {
        // Arrange
        var bicep = File.ReadAllText(Path.Combine(FindRepoRoot(), "Infrastructure", "functions.bicep"));
        var names = new[]
        {
            DiscoverySubmissionApplyQueueMessage.QueueName, DiscoverySubmissionApplyQueueMessage.PoisonQueueName,
            PodcastBacklogConfirmQueueMessage.QueueName, PodcastBacklogConfirmQueueMessage.QueueName + "-poison",
            PodcastKindTransferQueueMessage.QueueName, PodcastKindTransferQueueMessage.QueueName + "-poison"
        };

        // Act
        var undeclared = names.Where(n => !bicep.Contains($"name: '{n}'")).ToList();

        // Assert
        undeclared.Should().BeEmpty();
    }

    private static string FindRepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null && !File.Exists(Path.Combine(directory.FullName, "RedditPodcastPoster.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("RedditPodcastPoster.slnx not found.");
    }
}
