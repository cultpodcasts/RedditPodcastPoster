namespace CultPodcasts.DatabasePublisher.Consistency;

/// <summary>
/// A child (podcast episode, TV show episode or news report) that was in a file of the previous publish, whose file
/// is still published, and that is in no file of this publish. Cosmos is the source of truth, so this is a deletion
/// there; it is reported, never refused.
/// </summary>
public sealed record VanishedChild(string FileKey, Guid ChildId);

/// <summary>How many children a still-published file had in the previous publish and has in this one.</summary>
public sealed record ChildCountChange(string FileKey, int Before, int After);
