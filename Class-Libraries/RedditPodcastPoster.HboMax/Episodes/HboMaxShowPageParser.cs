using System.Text.Json;
using System.Text.RegularExpressions;

namespace RedditPodcastPoster.HboMax.Episodes;

/// <summary>An episode a HBO Max show page lists. <see cref="Path"/> is the page's own <c>episodeUrl</c>.</summary>
public sealed record HboMaxPageEpisode(int EpisodeNumber, string Title, string Path);

/// <summary>
/// A season the page names. A show page carries the episodes of one season only; the others are empty.
/// <see cref="ListedEntries"/> counts the entries on the page, including any that could not be read.
/// </summary>
public sealed record HboMaxPageSeason(
    int SeasonNumber,
    int? DeclaredEpisodes,
    int ListedEntries,
    IReadOnlyList<HboMaxPageEpisode> Episodes);

/// <summary>
/// Reads the seasons and episodes a public HBO Max show or season page embeds in <c>__NEXT_DATA__</c> (#1811).
/// No script is run and no account is needed.
/// </summary>
public static partial class HboMaxShowPageParser
{
    /// <summary>The seasons on the page, in order; empty when the page holds none that can be read.</summary>
    public static IReadOnlyList<HboMaxPageSeason> Parse(string html)
    {
        var match = NextDataRegex().Match(html ?? string.Empty);
        if (!match.Success)
        {
            return [];
        }

        try
        {
            using var document = JsonDocument.Parse(match.Groups[1].Value);
            var seasons = new Dictionary<int, HboMaxPageSeason>();
            Walk(document.RootElement, seasons);
            return seasons.Values.OrderBy(x => x.SeasonNumber).ToList();
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static void Walk(JsonElement element, Dictionary<int, HboMaxPageSeason> seasons)
    {
        if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in element.EnumerateArray())
            {
                Walk(item, seasons);
            }

            return;
        }

        if (element.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        if (Number(element, "seasonNumber") is { } number &&
            element.TryGetProperty("episodes", out var list) && list.ValueKind == JsonValueKind.Array)
        {
            var episodes = list.EnumerateArray().Select(ReadEpisode).OfType<HboMaxPageEpisode>().ToList();
            // The page holds the same season more than once; keep the fullest copy.
            if (!seasons.TryGetValue(number, out var held) || episodes.Count > held.Episodes.Count)
            {
                seasons[number] = new HboMaxPageSeason(
                    number, Number(element, "numberOfEpisodes"), list.GetArrayLength(), episodes);
            }
        }

        foreach (var property in element.EnumerateObject())
        {
            Walk(property.Value, seasons);
        }
    }

    private static HboMaxPageEpisode? ReadEpisode(JsonElement episode)
    {
        if (episode.ValueKind != JsonValueKind.Object ||
            Number(episode, "episodeNumber") is not { } number ||
            Text(episode, "episodeUrl") is not { } path ||
            !episode.TryGetProperty("title", out var titles))
        {
            return null;
        }

        var title = titles.ValueKind == JsonValueKind.Object
            ? Text(titles, "full") ?? Text(titles, "short")
            : titles.ValueKind == JsonValueKind.String ? titles.GetString() : null;
        return string.IsNullOrWhiteSpace(title) ? null : new HboMaxPageEpisode(number, title.Trim(), path);
    }

    private static int? Number(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out var value))
        {
            return null;
        }

        return value.ValueKind switch
        {
            JsonValueKind.Number when value.TryGetInt32(out var number) => number,
            JsonValueKind.String when int.TryParse(value.GetString(), out var number) => number,
            _ => null
        };
    }

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    [GeneratedRegex("<script id=\"__NEXT_DATA__\"[^>]*>(.*?)</script>", RegexOptions.Singleline)]
    private static partial Regex NextDataRegex();
}
