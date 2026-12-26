namespace CultPodcasts.DatabasePublisher.Consistency;

/// <summary>
/// Finds the children (podcast episodes, TV show episodes, news reports) that were in a still-published file of
/// the previous publish and are in no file of this one. Information only: Cosmos is the source of truth and a
/// child that is gone from it is deleted from the file, never a reason to refuse the run.
/// </summary>
public static class VanishedChildren
{
    /// <param name="stagedChildIds">The child ids of every file this run writes, by file key.</param>
    public static (IReadOnlyList<VanishedChild> Vanished, IReadOnlyList<ChildCountChange> Counts) Find(
        IReadOnlyCollection<BaselineFile> baseline,
        PublicationPlan plan,
        IReadOnlyDictionary<string, IReadOnlyList<Guid>> stagedChildIds)
    {
        // By item id, not key: a rename onto a key another file held would compare with the wrong file, or none.
        var baselineById = baseline.Where(b => b.Id is not null).ToLookup(b => b.Id!.Value);
        // A child published in any file (or a film, which takes its episode's id) has moved, not vanished.
        var stillPublished = stagedChildIds.Values.SelectMany(ids => ids)
            .Concat(plan.Files.Where(f => f.Item.Kind == PublicKind.Film).Select(f => f.Item.Id))
            .ToHashSet();

        var vanished = new List<VanishedChild>();
        var counts = new List<ChildCountChange>();
        foreach (var file in plan.Files.OrderBy(f => f.Item.FileKey, StringComparer.Ordinal))
        {
            var key = file.MovedFromKey ?? file.Item.FileKey;
            var previous = baselineById[file.Item.Id].OrderByDescending(b => b.FileKey == key).FirstOrDefault();
            if (previous is null ||
                !stagedChildIds.TryGetValue(file.Item.FileKey, out var after))
            {
                continue;
            }

            var before = previous.PublishedChildIds.Distinct().ToList();
            vanished.AddRange(before.Where(id => !stillPublished.Contains(id)).Select(id => new VanishedChild(file.Item.FileKey, id)));
            if (before.Count != after.Count)
            {
                counts.Add(new ChildCountChange(file.Item.FileKey, before.Count, after.Count));
            }
        }

        return (vanished, counts);
    }
}
