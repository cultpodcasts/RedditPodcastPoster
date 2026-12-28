namespace RedditPodcastPoster.Persistence.Configuration;

/// <summary>The playable audit log (#1937), section <c>playableAudit</c>. Absent means off.</summary>
public sealed class PlayableAuditOptions
{
    /// <summary>
    /// Whether changes are recorded. Not to be turned on before the <c>/auditLog/*</c> indexing exclusion is live and
    /// moves carry the log.
    /// </summary>
    public bool Enabled { get; set; }
}
