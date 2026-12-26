using System.Text.Json;

namespace RemovedContentReport.Availability;

/// <summary>One catalogue item that holds a YouTube video, as the search catalogue export gives it.</summary>
public sealed record CatalogueVideoItem(
    string Id,
    string Kind,
    string Title,
    string PrimaryYouTubeId,
    IReadOnlyList<string> AlternateYouTubeIds,
    string Release);

/// <summary>
/// Reads an export of <c>search_docs</c> rows (#2145). Rows are taken from anywhere in the JSON, so a bare array
/// and the wrapped answer of a D1 query both work. A row without a <c>youtube_id</c> is not an item to check.
/// </summary>
public static class CatalogueVideoExport
{
    public static IReadOnlyList<CatalogueVideoItem> Read(string json)
    {
        using var document = JsonDocument.Parse(json);
        var items = new List<CatalogueVideoItem>();
        Collect(document.RootElement, items);
        return items;
    }

    private static void Collect(JsonElement element, List<CatalogueVideoItem> items)
    {
        if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var child in element.EnumerateArray())
            {
                Collect(child, items);
            }

            return;
        }

        if (element.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        if (element.TryGetProperty("youtube_id", out _))
        {
            var primary = Text(element, "youtube_id");
            if (primary.Length > 0)
            {
                items.Add(new CatalogueVideoItem(
                    Text(element, "id"),
                    Text(element, "kind"),
                    Text(element, "title"),
                    primary,
                    Alternates(element),
                    Text(element, "release")));
            }

            return;
        }

        foreach (var property in element.EnumerateObject())
        {
            Collect(property.Value, items);
        }
    }

    private static string Text(JsonElement row, string name) =>
        row.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()!.Trim()
            : string.Empty;

    /// <summary>Tokens are <c>{youTubeId}|{release}|{channelName}</c>, held as an array or as its JSON text.</summary>
    private static IReadOnlyList<string> Alternates(JsonElement row)
    {
        if (!row.TryGetProperty("youtube_alternates", out var value))
        {
            return [];
        }

        string?[] tokens;
        if (value.ValueKind == JsonValueKind.Array)
        {
            tokens = value.EnumerateArray().Select(x => x.GetString()).ToArray();
        }
        else
        {
            var text = Text(row, "youtube_alternates");
            tokens = text.StartsWith('[') ? JsonSerializer.Deserialize<string?[]>(text)! : [text];
        }

        return tokens
            .Select(x => (x ?? string.Empty).Split('|')[0].Trim())
            .Where(x => x.Length > 0)
            .ToArray();
    }
}
