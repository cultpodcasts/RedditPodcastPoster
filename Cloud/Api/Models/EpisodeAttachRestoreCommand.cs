using System.Text.Json;

namespace Api.Models;

/// <summary>
/// Undo of an episode-to-catalogue attach (RPP #1876). <paramref name="Episode"/> is the raw dump JSON of the
/// episode row (<c>episode/&lt;id&gt;.json</c> as written by the CosmosDbDownloader); the service reads it with the
/// persistence serializer options, not the HTTP binder's.
/// </summary>
public sealed record EpisodeAttachRestoreCommand(
    Guid PodcastId,
    Guid EpisodeId,
    EpisodeAttachRestoreRequest Request);

public sealed record EpisodeAttachRestoreRequest(
    EpisodeAttachKind AttachKind,
    EpisodeAttachTargetKind TargetKind,
    Guid TargetId,
    JsonElement Episode);
