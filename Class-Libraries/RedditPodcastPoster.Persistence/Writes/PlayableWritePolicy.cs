using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Persistence.Abstractions.Auditing;
using RedditPodcastPoster.Persistence.Configuration;
using RedditPodcastPoster.Persistence.Providers;

namespace RedditPodcastPoster.Persistence.Writes;

/// <summary>
/// What a playable write does with <c>auditLog</c> (#1937; <c>docs/playable-audit-log.md</c>). The stored document is
/// the only source of the log, whether or not the writer is on; when it is on, one <see cref="AuditRecord"/> is
/// appended for each change.
/// </summary>
public sealed class PlayableWritePolicy(
    IAuditActorAccessor actors,
    IOptions<PlayableAuditOptions> options,
    TimeProvider time,
    ILogger<PlayableWritePolicy> logger) : IPlayableWritePolicy
{
    /// <summary>The item size from which each recorded change is warned about.</summary>
    public const int WarnBytes = 500 * 1024;

    /// <summary>The item size no record may take it past, so that the 2 MB limit never refuses a save.</summary>
    public const int StopBytes = 1536 * 1024;

    private const int RecordBytes = 1024;
    private const int ValueLength = 256;
    private const string Log = "auditLog";
    private static readonly string[] NotRecorded = ["_rid", "_self", "_etag", "_attachments", "_ts", Log];
    private static readonly string[] NameOnly = ["description", "image", "artwork"];
    private static readonly JsonSerializerOptions Written = new JsonSerializerOptionsProvider().GetJsonSerializerOptions();

    public bool Enabled => options.Value?.Enabled == true;

    /// <summary>
    /// Puts the stored log on the item, replacing whatever the caller holds. With no stored item there is no log,
    /// except the one a move carries (<see cref="PlayableAuditCarry"/>), whether or not the writer is on.
    /// </summary>
    internal static void SourceLog(JsonElement? stored, IPlayable item) =>
        item.AuditLog = stored is null && item.MovedFrom is { } moved ? moved.Log?.ToList() : StoredLog(stored);

    internal static List<AuditRecord>? StoredLog(JsonElement? stored) =>
        stored is { } document && document.TryGetProperty(Log, out var log) && log.ValueKind == JsonValueKind.Array
            ? log.Deserialize<List<AuditRecord>>(Written)
            : null;

    public void Append(JsonElement stored, IPlayable item)
    {
        if (!Enabled)
        {
            return;
        }

        var after = JsonSerializer.SerializeToNode(item, item.GetType(), Written)!.AsObject();
        if (Record(JsonObject.Create(stored)!, after) is { } record)
        {
            item.AuditLog = Add(item.AuditLog, record, after, item.GetType().Name, after["id"]?.ToString());
        }
    }

    public void AppendRestored(IPlayable item)
    {
        if (!Enabled || item.AuditLog is not { Count: > 0 })
        {
            return;
        }

        var after = JsonSerializer.SerializeToNode(item, item.GetType(), Written)!.AsObject();
        item.AuditLog = Add(item.AuditLog, NewRecord("restored"), after, item.GetType().Name, after["id"]?.ToString());
    }

    public void AppendMovedIn(IPlayable item)
    {
        if (!Enabled || item.MovedFrom is not { } moved)
        {
            return;
        }

        var after = JsonSerializer.SerializeToNode(item, item.GetType(), Written)!.AsObject();
        var record = NewRecord("moved-in");
        record.Fields.Add(new AuditFieldChange
        {
            Field = "parentId",
            Before = moved.FromParentId,
            After = PlayableAuditCarry.ParentId(item)
        });
        item.AuditLog = Add(item.AuditLog, record, after, item.GetType().Name, after["id"]?.ToString());
    }

    public bool TryAppend(
        JsonElement stored,
        IReadOnlyDictionary<string, JsonNode?> changes,
        string kind,
        Guid id,
        out List<AuditRecord>? log)
    {
        var after = JsonObject.Create(stored)!;
        foreach (var (name, value) in changes)
        {
            if (value is null)
            {
                after.Remove(name);
            }
            else
            {
                after[name] = value.DeepClone();
            }
        }

        log = StoredLog(stored);
        if (Record(JsonObject.Create(stored)!, after) is not { } record)
        {
            return false;
        }

        log = Add(log, record, after, kind, id.ToString());
        return true;
    }

    private List<AuditRecord>? Add(List<AuditRecord>? log, AuditRecord record, JsonObject after, string kind, string? id)
    {
        List<AuditRecord> next = [..log ?? [], record];
        after[Log] = JsonSerializer.SerializeToNode(next, Written);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(after, Written).Length;
        if (bytes > StopBytes)
        {
            logger.LogError(
                "PlayableAudit.LogFull kind='{Kind}' id='{Id}' bytes='{Bytes}': the change is saved without a record.",
                kind, id, bytes);
            return log;
        }

        if (bytes > WarnBytes)
        {
            logger.LogWarning("PlayableAudit.LogNearLimit kind='{Kind}' id='{Id}' bytes='{Bytes}'.", kind, id, bytes);
        }

        return next;
    }

    private AuditRecord NewRecord(string op) => new()
    {
        At = time.GetUtcNow().UtcDateTime,
        Actor = Actor(),
        Op = op
    };

    private AuditRecordActor Actor()
    {
        switch (actors.Current)
        {
            case { Kind: AuditActorKind.Person } person:
                return new AuditRecordActor { Kind = "person", Subject = person.Subject };
            case { } system:
                return new AuditRecordActor { Kind = "system", Task = system.Task, ClientId = system.ClientId };
            default:
                logger.LogWarning("PlayableAudit.Unattributed: a playable was changed with no actor set.");
                return new AuditRecordActor { Kind = "system", Task = "unattributed" };
        }
    }

    /// <returns>Null when no recorded member differs.</returns>
    private AuditRecord? Record(JsonObject before, JsonObject after)
    {
        var changes = after.Select(x => x.Key)
            .Concat(before.Select(x => x.Key).Where(x => !after.ContainsKey(x)))
            .Where(x => !NotRecorded.Contains(x) && !JsonNode.DeepEquals(before[x], after[x]))
            .ToList();
        if (changes.Count == 0)
        {
            return null;
        }

        var record = NewRecord(Operation(before, after));
        foreach (var name in changes)
        {
            record.Fields.Add(Change(name, before[name], after[name]));
            if (JsonSerializer.SerializeToUtf8Bytes(record, Written).Length > RecordBytes)
            {
                record.Fields.RemoveAt(record.Fields.Count - 1);
                record.Truncated = true;
                record.More = changes.Count - record.Fields.Count;
                break;
            }
        }

        return record;
    }

    private static string Operation(JsonObject before, JsonObject after) =>
        (IsRemoved(before), IsRemoved(after)) switch
        {
            (false, true) => "removed",
            (true, false) => "unremoved",
            _ => "update"
        };

    private static bool IsRemoved(JsonObject document) => document["removed"]?.GetValueKind() == JsonValueKind.True;

    private static AuditFieldChange Change(string name, JsonNode? before, JsonNode? after) =>
        !NameOnly.Any(x => name.Contains(x, StringComparison.OrdinalIgnoreCase)) && IsSmall(before) && IsSmall(after)
            ? new AuditFieldChange { Field = name, Before = Value(before), After = Value(after) }
            : new AuditFieldChange { Field = name, Changed = true };

    private static bool IsSmall(JsonNode? node) =>
        node is null ||
        (node is JsonValue value &&
         (value.GetValueKind() != JsonValueKind.String || value.GetValue<string>().Length <= ValueLength));

    private static object? Value(JsonNode? node) =>
        node is null ? null : JsonSerializer.SerializeToElement(node, Written);
}
