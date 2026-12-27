namespace RedditPodcastPoster.Persistence.Abstractions.Auditing;

public interface IAuditActorAccessor
{
    /// <summary>The writer at this point of execution, or null when nothing has said (unattributed).</summary>
    AuditActor? Current { get; }
}
