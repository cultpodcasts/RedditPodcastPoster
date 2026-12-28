using System.Text.Json.Serialization;
using Api.Contracts;

namespace Api.Dtos;

/// <summary>
/// Query read model of the known-term previews (#2167): the entry for the literal before and after the write.
/// Nothing is changed.
/// </summary>
[ExportContract]
public sealed class KnownTermPreviewResponse
{
    [JsonPropertyName("language")]
    public required string Language { get; init; }

    [JsonPropertyName("literal")]
    public required string Literal { get; init; }

    /// <summary>False when the write would refuse the request; <see cref="Error"/> says why.</summary>
    [JsonPropertyName("wouldBeAccepted")]
    public required bool WouldBeAccepted { get; init; }

    /// <summary>False when the stored entry would be the same afterwards.</summary>
    [JsonPropertyName("wouldChange")]
    public required bool WouldChange { get; init; }

    /// <summary>The stored entry, absent when the literal is not listed.</summary>
    [JsonPropertyName("before")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public KnownTermPreviewEntry? Before { get; init; }

    /// <summary>The entry the write would leave, absent when the literal would not be listed.</summary>
    [JsonPropertyName("after")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public KnownTermPreviewEntry? After { get; init; }

    [JsonPropertyName("error")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Error { get; init; }
}

[ExportContract]
public sealed class KnownTermPreviewEntry
{
    [JsonPropertyName("literal")]
    public required string Literal { get; init; }

    [JsonPropertyName("pattern")]
    public required string Pattern { get; init; }

    [JsonPropertyName("options")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Options { get; init; }
}
