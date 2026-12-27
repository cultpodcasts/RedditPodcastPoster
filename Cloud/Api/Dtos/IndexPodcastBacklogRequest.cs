using System.Text.Json.Serialization;

namespace Api.Dtos;

/// <summary>
/// Optional request body for <c>POST podcast/index/{name}/backlog</c> (#1656).
/// When <see cref="RequirePreview"/> is true (a confirm following a preview that returned <c>previewExpiresUtc</c>),
/// an expired or missing preview hand-off returns HTTP 409 <c>{ reason: "previewExpired" }</c> instead of running the
/// slow full catalogue walk. Omitting the body (empty, whitespace, <c>null</c>, or <c>{}</c>, with or without a
/// <c>Content-Type</c>) keeps <see cref="RequirePreview"/> false for a direct backlog index without a preview.
/// A malformed body is HTTP 400. The controller reads the body itself via <c>IndexPodcastBacklogRequestReader</c>
/// (not <c>[FromBody]</c>), only after the caller is authorised.
/// </summary>
public sealed class IndexPodcastBacklogRequest
{
    [JsonPropertyName("requirePreview")]
    public bool RequirePreview { get; set; }
}
