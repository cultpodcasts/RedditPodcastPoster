namespace RedditPodcastPoster.Persistence.Abstractions.Auditing;

/// <summary>
/// The actor of the current flow of execution, over the host's own task. The scopes are static so that the code that
/// knows the actor (a request, a function, a pass) need not be handed the accessor.
/// </summary>
public sealed class AuditActorAccessor(string? hostAssemblyName) : IAuditActorAccessor
{
    private static readonly AsyncLocal<AuditActor?> Ambient = new();

    private readonly AuditActor? _host =
        AuditTaskNames.ForHost(hostAssemblyName) is { } task ? AuditActor.System(task) : null;

    public AuditActor? Current => Ambient.Value ?? _host;

    /// <summary>
    /// Writes as <paramref name="actor"/> until disposed. A system task never replaces a person: what a curator's
    /// request sets off is still the curator's write.
    /// </summary>
    public static IDisposable Begin(AuditActor actor)
    {
        var scope = new Scope(Ambient.Value);
        if (actor.Kind == AuditActorKind.Person || Ambient.Value?.Kind != AuditActorKind.Person)
        {
            Ambient.Value = actor;
        }

        return scope;
    }

    /// <summary>
    /// Narrows the current task to <paramref name="task"/> until disposed, only when it is one of
    /// <paramref name="from"/>, so that a console tool or a person is never renamed by the code it calls.
    /// </summary>
    public static IDisposable Refine(string task, params string[] from)
    {
        var scope = new Scope(Ambient.Value);
        if (Ambient.Value is { Kind: AuditActorKind.System } current && from.Contains(current.Task))
        {
            Ambient.Value = AuditActor.System(task, current.ClientId, current.Reference);
        }

        return scope;
    }

    private sealed class Scope(AuditActor? previous) : IDisposable
    {
        public void Dispose() => Ambient.Value = previous;
    }
}
