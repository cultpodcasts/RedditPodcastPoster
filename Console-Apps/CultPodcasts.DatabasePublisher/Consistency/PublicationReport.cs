namespace CultPodcasts.DatabasePublisher.Consistency;

/// <summary>
/// The plan of a run and whether it was carried out (it is not when the plan is blocked); the path of the
/// migration manifest when one was written. <paramref name="VanishedChildren"/> and <paramref name="ChildCounts"/>
/// are for information only (empty when nothing was built): children that left a still-published file, and the
/// before and after child count of each file whose count changed.
/// </summary>
public sealed record PublicationReport(
    PublicationPlan Plan,
    bool Applied,
    string? MigrationsFile = null,
    IReadOnlyList<VanishedChild>? VanishedChildren = null,
    IReadOnlyList<ChildCountChange>? ChildCounts = null)
{
    public IReadOnlyList<VanishedChild> VanishedChildren { get; } = VanishedChildren ?? [];

    public IReadOnlyList<ChildCountChange> ChildCounts { get; } = ChildCounts ?? [];
}
