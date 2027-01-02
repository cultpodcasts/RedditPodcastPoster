namespace RedditPodcastPoster.ContentPublisher.Models;

/// <summary>
/// R2 object <c>discovery-submission-badges</c> (#2261): the open supervisor queue reduced to what the reader needs to
/// apply the per-caller rule of <c>DiscoverySubmissionRules.CanReview</c>. Subjects are published only as
/// <see cref="Publishers.DiscoveryBadgePublisher.HashSubject"/> values.
/// </summary>
public class DiscoverySubmissionBadges
{
    public int Version { get; set; } = 1;
    public DateTime PublishedAt { get; set; }

    /// <summary>One entry per distinct (submitter, supervisor list) with submissions a supervisor still counts.</summary>
    public IReadOnlyList<DiscoverySubmissionBadgeEntry> Entries { get; set; } = [];
}

public class DiscoverySubmissionBadgeEntry
{
    public required string Submitter { get; set; }

    /// <summary><c>null</c> (omitted) when any supervisor may review.</summary>
    public IReadOnlyList<string>? Supervisors { get; set; }

    public int Count { get; set; }
}

/// <summary>R2 object <c>discovery-hold-badges</c> (#2261).</summary>
public class DiscoveryHoldBadges
{
    public int Version { get; set; } = 1;
    public DateTime PublishedAt { get; set; }

    /// <summary>
    /// One UTC expiry per open identity hold. Holds expire by Cosmos ttl with no write, so the reader counts only the
    /// entries later than now.
    /// </summary>
    public IReadOnlyList<DateTime> ExpiresAt { get; set; } = [];
}

/// <summary>
/// R2 object <c>late-upload-badges</c> (#2308): the undecided late uploads, reduced to what the reader needs. A curator
/// counts <see cref="Open"/>. A supervisor also counts the <see cref="Awaiting"/> entries they may review (the same
/// per-caller rule as <see cref="DiscoverySubmissionBadges"/>).
/// </summary>
public class LateUploadBadges
{
    public int Version { get; set; } = 1;
    public DateTime PublishedAt { get; set; }

    /// <summary>Uploads with no choice waiting for a supervisor.</summary>
    public int Open { get; set; }

    /// <summary>Supervised choices waiting for a supervisor, one entry per distinct (submitter, supervisor list).</summary>
    public IReadOnlyList<DiscoverySubmissionBadgeEntry> Awaiting { get; set; } = [];
}
