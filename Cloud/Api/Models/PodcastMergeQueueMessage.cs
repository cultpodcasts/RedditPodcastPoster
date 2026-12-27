namespace Api.Models;

/// <summary>Work for the merge worker. The job document holds everything else.</summary>
public sealed class PodcastMergeQueueMessage
{
    public const string QueueName = "podcast-merge";

    public Guid MergeId { get; set; }
}
