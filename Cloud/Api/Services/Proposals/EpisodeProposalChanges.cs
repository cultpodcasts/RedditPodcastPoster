using System.Text.Json;
using Api.Models;
using Episode = RedditPodcastPoster.Models.Episodes.Episode;

namespace Api.Services.Proposals;

/// <summary>
/// The fields an episode edit proposal may change (cultpodcasts/Api#569), checked and typed. A field is read from an
/// episode as the proposal read answers it: stored title and description, null search terms as "", null subjects as [].
/// </summary>
public sealed class EpisodeProposalChanges
{
    private readonly IReadOnlyList<Field> _fields;

    private EpisodeProposalChanges(IReadOnlyList<Field> fields) => _fields = fields;

    /// <summary>
    /// Null when there is no change, a field is not allowed or repeated, or a value is of the wrong type or too long.
    /// </summary>
    public static EpisodeProposalChanges? Parse(IReadOnlyList<ProposedChange?>? changes)
    {
        if (changes is not { Count: > 0 })
        {
            return null;
        }

        var fields = new List<Field>(changes.Count);
        foreach (var change in changes)
        {
            if (change?.Field is not { } name ||
                fields.Any(x => x.Name == name) ||
                Value(name, change.Before) is not { } before ||
                Value(name, change.After) is not { } after ||
                !WithinLimits(name, after))
            {
                return null;
            }

            fields.Add(new Field(name, before, after));
        }

        return new EpisodeProposalChanges(fields);
    }

    /// <summary>True when every named field of <paramref name="episode"/> still holds its <c>before</c> value.</summary>
    public bool IsUnmoved(Episode episode) => _fields.All(x => Same(Current(x.Name, episode), x.Before));

    /// <summary>The named fields as <paramref name="episode"/> holds them now.</summary>
    public IReadOnlyDictionary<string, object> CurrentValues(Episode episode) =>
        _fields.ToDictionary(x => x.Name, x => Current(x.Name, episode));

    /// <summary>A change of the named fields to their <c>after</c> values, and of nothing else.</summary>
    public EpisodeChangeRequest ToChangeRequest() => new()
    {
        Title = (string?)After("title"),
        Description = (string?)After("description"),
        SearchTerms = (string?)After("searchTerms"),
        Subjects = (string[]?)After("subjects"),
        Ignored = (bool?)After("ignored"),
        Removed = (bool?)After("removed")
    };

    private object? After(string name) => _fields.FirstOrDefault(x => x.Name == name)?.After;

    private static object? Value(string field, JsonElement value) => field switch
    {
        "title" or "description" or "searchTerms" =>
            value.ValueKind == JsonValueKind.String ? value.GetString() : null,
        "subjects" =>
            value.ValueKind == JsonValueKind.Array && value.EnumerateArray().All(x => x.ValueKind == JsonValueKind.String)
                ? value.EnumerateArray().Select(x => x.GetString()!).ToArray()
                : null,
        "ignored" or "removed" =>
            value.ValueKind is JsonValueKind.True or JsonValueKind.False ? value.GetBoolean() : null,
        _ => null
    };

    private static bool WithinLimits(string field, object value) => field switch
    {
        "title" => value is string title && !string.IsNullOrWhiteSpace(title) && title.Length <= 500,
        "description" => ((string)value).Length <= 10_000,
        "searchTerms" => ((string)value).Length <= 1000,
        "subjects" => value is string[] { Length: <= 30 } subjects &&
                      subjects.All(x => !string.IsNullOrWhiteSpace(x) && x.Length <= 100),
        _ => true
    };

    private static object Current(string field, Episode episode) => field switch
    {
        "title" => episode.Title ?? "",
        "description" => episode.Description ?? "",
        "searchTerms" => episode.SearchTerms ?? "",
        "subjects" => (episode.Subjects ?? []).ToArray(),
        "ignored" => episode.Ignored,
        "removed" => episode.IsRemoved(),
        _ => throw new ArgumentOutOfRangeException(nameof(field), field, "Not a proposable field.")
    };

    private static bool Same(object current, object before) => current is string[] names
        ? names.SequenceEqual((string[])before, StringComparer.Ordinal)
        : current.Equals(before);

    private sealed record Field(string Name, object Before, object After);
}
