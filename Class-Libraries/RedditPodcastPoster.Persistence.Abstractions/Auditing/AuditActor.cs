namespace RedditPodcastPoster.Persistence.Abstractions.Auditing;

public enum AuditActorKind
{
    Person,
    System
}

/// <summary>
/// Who is writing (#1937). A person is their token subject and nothing else; a system writer is a task name, with the
/// client id when the call came from a machine token.
/// </summary>
public sealed record AuditActor
{
    private AuditActor(
        AuditActorKind kind, string? subject, string? task, string? clientId, string? reference = null)
    {
        Kind = kind;
        Subject = subject;
        Task = task;
        ClientId = clientId;
        Reference = reference;
    }

    public AuditActorKind Kind { get; }
    public string? Subject { get; }
    public string? Task { get; }
    public string? ClientId { get; }

    /// <summary>The agent audit id of the call that made the change (#2200).</summary>
    public string? Reference { get; }

    public static AuditActor Person(string subject)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(subject);
        return new AuditActor(AuditActorKind.Person, subject, null, null);
    }

    public static AuditActor System(string task, string? clientId = null, string? reference = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(task);
        return new AuditActor(AuditActorKind.System, null, task, clientId, reference);
    }
}
