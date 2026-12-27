using System.Text.Json;
using System.Text.Json.Nodes;
using RedditPodcastPoster.Models.Catalogue;

namespace RedditPodcastPoster.Persistence.Writes;

/// <summary>Records changes in a playable's audit log (#1937). See <see cref="PlayableWritePolicy"/>.</summary>
public interface IPlayableWritePolicy
{
    bool Enabled { get; }

    /// <summary>Appends the record of what <paramref name="item"/> changes in the stored document.</summary>
    void Append(JsonElement stored, IPlayable item);

    /// <summary>Records that an item with a history was brought back into a place that did not hold it.</summary>
    void AppendRestored(IPlayable item);

    /// <summary>Appends <c>moved-in</c> to an item being created by a move; does nothing for any other item.</summary>
    void AppendMovedIn(IPlayable item);

    /// <summary>For a partial patch of the stored document.</summary>
    /// <param name="changes">Top-level members being set; a null value removes the member.</param>
    /// <returns>False when the patch changes nothing; otherwise the log to set with it.</returns>
    bool TryAppend(
        JsonElement stored,
        IReadOnlyDictionary<string, JsonNode?> changes,
        string kind,
        Guid id,
        out List<AuditRecord>? log);
}
