using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace EpisodeLanguageRedetectApply;

/// <summary>One episode's change. A null language is English (docs/episode-language.md).</summary>
public sealed record LanguagePlanItem(
    Guid PodcastId,
    string PodcastName,
    Guid EpisodeId,
    string Title,
    string DescriptionStart,
    string? OldLanguage,
    string? NewLanguage,
    string Evidence);

/// <summary>The reviewed list of changes. Delete an item from <see cref="Items"/> to leave that episode alone.</summary>
public sealed record LanguagePlan(bool Revert, List<LanguagePlanItem> Items)
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    /// <summary>Binds an approval to exactly these changes: editing the file changes the phrase.</summary>
    public string ApprovalPhrase()
    {
        var lines = Items
            .Select(i => $"{i.PodcastId:N}|{i.EpisodeId:N}|{i.OldLanguage}|{i.NewLanguage}")
            .Order(StringComparer.Ordinal);
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', lines))));
        return $"{(Revert ? "REVERT" : "APPLY")}-LANGUAGE {Items.Count} {hash[..12]}";
    }

    /// <summary>The plan that undoes this one. Undoing a revert is an ordinary apply again.</summary>
    public LanguagePlan Reversed() =>
        new(!Revert, Items.Select(i => i with { OldLanguage = i.NewLanguage, NewLanguage = i.OldLanguage }).ToList());

    public string ToJson() => JsonSerializer.Serialize(this, Options);

    public static LanguagePlan FromJson(string json) =>
        JsonSerializer.Deserialize<LanguagePlan>(json, Options) is { Items: not null } plan
            ? plan
            : throw new JsonException("The plan file has no items.");
}
