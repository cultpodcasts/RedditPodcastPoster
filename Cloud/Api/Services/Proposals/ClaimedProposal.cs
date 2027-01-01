using System.Text.Json;
using System.Text.Json.Serialization;

namespace Api.Services.Proposals;

/// <summary>
/// An edit proposal an approver holds the claim on, as the api Worker answers <c>GET private/proposals/{id}</c>
/// (cultpodcasts/Api#603). Every member is required, so a body that leaves one out is unreadable rather than lax:
/// <see cref="Supervisors"/> may be an explicit null (any supervisor), never absent.
/// </summary>
public record ClaimedProposal
{
    [JsonRequired]
    public Guid Id { get; init; }

    [JsonRequired]
    public string? Type { get; init; }

    [JsonRequired]
    public Guid PodcastId { get; init; }

    [JsonRequired]
    public Guid EpisodeId { get; init; }

    [JsonRequired]
    public IReadOnlyList<ProposedChange?>? Changes { get; init; }

    /// <summary>Who suggested the change.</summary>
    [JsonRequired]
    public string? Submitter { get; init; }

    /// <summary>The submitter's named supervisors; null when any supervisor may decide.</summary>
    [JsonRequired]
    public IReadOnlyList<string>? Supervisors { get; init; }

    /// <summary>The approver holding the claim; it is applied for that caller alone.</summary>
    [JsonRequired]
    public string? ClaimedBy { get; init; }
}

public record ProposedChange
{
    [JsonRequired]
    public string? Field { get; init; }

    [JsonRequired]
    public JsonElement Before { get; init; }

    [JsonRequired]
    public JsonElement After { get; init; }
}
