using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace LatePublicationReplay;

/// <summary>Reads the local backup (never writes to it).</summary>
public static partial class Backup
{
    [GeneratedRegex(@"/id(\d+)\?i=(\d+)")]
    private static partial Regex AppleUrl();

    public static List<(string PodcastId, Ep Ep)> Load(string directory)
    {
        var bag = new ConcurrentBag<(string, Ep)>();
        Parallel.ForEach(Directory.EnumerateFiles(directory, "*.json"), new ParallelOptions { MaxDegreeOfParallelism = 16 },
            file =>
            {
                using var document = JsonDocument.Parse(File.ReadAllBytes(file));
                var root = document.RootElement;
                var apple = AppleUrl().Match(Text(Child(Child(root, "services"), "apple"), "url") ?? "");
                var youTubeId = Text(Child(root, "ids"), "youtube");
                bag.Add((Text(root, "podcastId") ?? "", new Ep(
                    Text(root, "id") ?? "",
                    Text(root, "podcastName") ?? "",
                    Text(root, "title") ?? "",
                    Text(root, "description") ?? "",
                    Seconds(Text(root, "duration")),
                    Has(root, "youtube"),
                    Has(root, "spotify"),
                    Has(root, "apple"))
                {
                    Removed = root.TryGetProperty("removed", out var removed) && removed.ValueKind == JsonValueKind.True,
                    Release = Date(Text(root, "release")),
                    YouTubeId = youTubeId,
                    AppleShowId = apple.Success ? long.Parse(apple.Groups[1].Value) : null,
                    AppleEpisodeId = apple.Success ? long.Parse(apple.Groups[2].Value) : null
                }));
            });
        return bag.OrderBy(x => x.Item2.Id, StringComparer.Ordinal).ToList();
    }

    public static DateTime Date(string? value) =>
        DateTime.TryParse(value, CultureInfo.InvariantCulture,
            DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var date)
            ? date
            : default;

    public static double? Seconds(string? value) =>
        TimeSpan.TryParse(value, CultureInfo.InvariantCulture, out var span) && span > TimeSpan.Zero
            ? span.TotalSeconds
            : null;

    public static JsonElement Child(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var child) ? child : default;

    public static string? Text(JsonElement element, string name) =>
        Child(element, name) is { ValueKind: JsonValueKind.String } child ? child.GetString() : null;

    private static bool Has(JsonElement root, string platform) =>
        !string.IsNullOrEmpty(Child(Child(root, "ids"), platform).ToString()) ||
        !string.IsNullOrEmpty(Text(Child(Child(root, "services"), platform), "url"));
}

/// <summary>Public, unauthenticated reads only, cached on disk so a rerun is offline.</summary>
public sealed class Public(string cacheDirectory)
{
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(60) };

    private async Task<string?> Cached(string key, Func<Task<HttpResponseMessage>> send, int delayMilliseconds,
        bool forbiddenIsThrottling = true)
    {
        Directory.CreateDirectory(cacheDirectory);
        var path = Path.Combine(cacheDirectory,
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..32] + ".json");
        if (File.Exists(path))
        {
            return await File.ReadAllTextAsync(path);
        }

        for (var attempt = 0; attempt < 3; attempt++)
        {
            await Task.Delay(delayMilliseconds);
            using var response = await send();
            if (response.IsSuccessStatusCode)
            {
                var body = await response.Content.ReadAsStringAsync();
                await File.WriteAllTextAsync(path, body);
                return body;
            }

            var throttled = response.StatusCode == HttpStatusCode.TooManyRequests ||
                            (forbiddenIsThrottling && response.StatusCode == HttpStatusCode.Forbidden);
            if (!throttled)
            {
                // A permanent refusal (private, removed or embedding disabled): remembered as an empty answer.
                await File.WriteAllTextAsync(path, "{}");
                return "{}";
            }

            await Task.Delay(TimeSpan.FromSeconds(60));
        }

        return null;
    }

    public async Task<List<Ep>> Search(string show)
    {
        var results = new List<Ep>();
        for (var skip = 0; ; skip += 200)
        {
            var request = JsonSerializer.Serialize(new
            {
                search = "",
                filter = $"(seriesName eq '{show.Replace("'", "''")}')",
                orderby = "release desc",
                top = 200,
                skip
            });
            var body = await Cached("search " + request, () => _http.PostAsync("https://api.cultpodcasts.com/search",
                new StringContent(request, Encoding.UTF8, "application/json")), 500)
                ?? throw new InvalidOperationException($"Public search failed for '{show}'.");
            using var document = JsonDocument.Parse(body);
            var page = document.RootElement.GetProperty("value").EnumerateArray().Select(x => new Ep(
                Backup.Text(x, "id") ?? "",
                show,
                Backup.Text(x, "title") ?? "",
                Backup.Text(x, "description") ?? "",
                Backup.Seconds(Backup.Text(x, "duration")),
                !string.IsNullOrEmpty(Backup.Text(x, "youtubeId")),
                !string.IsNullOrEmpty(Backup.Text(x, "spotifyId")),
                !string.IsNullOrEmpty(Backup.Child(x, "appleId").ToString()))
            {
                Release = Backup.Date(Backup.Text(x, "release")),
                YouTubeId = Backup.Text(x, "youtubeId"),
                AppleShowId = long.TryParse(Backup.Child(x, "podcastAppleId").ToString(), out var apple) ? apple : null
            }).ToList();
            results.AddRange(page);
            if (page.Count < 200)
            {
                return results;
            }
        }
    }

    public async Task<List<Ep>> Apple(long showId, string show)
    {
        var url = $"https://itunes.apple.com/lookup?id={showId}&media=podcast&entity=podcastEpisode&limit=200";
        var body = await Cached(url, () => _http.GetAsync(url), 3500);
        if (body == null)
        {
            return [];
        }

        using var document = JsonDocument.Parse(body);
        if (!document.RootElement.TryGetProperty("results", out var results))
        {
            return [];
        }

        return results.EnumerateArray()
            .Where(x => Backup.Text(x, "wrapperType") == "podcastEpisode")
            .Select(x => new Ep(
                "apple-" + Backup.Child(x, "trackId"),
                show,
                Backup.Text(x, "trackName") ?? "",
                Backup.Text(x, "description") ?? "",
                Backup.Child(x, "trackTimeMillis") is { ValueKind: JsonValueKind.Number } ms ? ms.GetDouble() / 1000 : null,
                false,
                false,
                true)
            {
                AppleEpisodeId = Backup.Child(x, "trackId") is { ValueKind: JsonValueKind.Number } id ? id.GetInt64() : null,
                AppleShowId = showId
            })
            .ToList();
    }

    public async Task<string?> YouTubeTitle(string videoId)
    {
        var url = "https://www.youtube.com/oembed?format=json&url=" +
                  Uri.EscapeDataString("https://www.youtube.com/watch?v=" + videoId);
        var body = await Cached(url, () => _http.GetAsync(url), 200, forbiddenIsThrottling: false);
        if (body == null)
        {
            return null;
        }

        using var document = JsonDocument.Parse(body);
        return Backup.Text(document.RootElement, "title");
    }
}
