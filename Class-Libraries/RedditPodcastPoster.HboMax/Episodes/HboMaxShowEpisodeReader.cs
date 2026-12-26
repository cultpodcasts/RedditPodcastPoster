using System.Net;
using System.Text.RegularExpressions;
using RedditPodcastPoster.HboMax.Extractors;
using RedditPodcastPoster.Models.Podcasts;

namespace RedditPodcastPoster.HboMax.Episodes;

/// <summary>An episode of a show on HBO Max, with its watch link.</summary>
public sealed record HboMaxListedEpisode(int SeasonNumber, int EpisodeNumber, string Title, Uri Url);

/// <summary>
/// <see cref="Error"/> is set when the show page could not be read. <see cref="IncompleteSeasons"/> names seasons whose
/// episodes could not all be read.
/// </summary>
public sealed record HboMaxShowEpisodes(
    IReadOnlyList<HboMaxListedEpisode> Episodes,
    IReadOnlyList<int> IncompleteSeasons,
    string? Error = null);

public interface IHboMaxShowEpisodeReader
{
    Task<HboMaxShowEpisodes> Read(Uri showUrl, CancellationToken cancellationToken);
}

public partial class HboMaxShowEpisodeReader(IHttpClientFactory httpClientFactory) : IHboMaxShowEpisodeReader
{
    /// <summary>True for an https HBO Max show page (or one of its season pages).</summary>
    public static bool IsShowPage(Uri url)
    {
        var host = ServiceCatalog.CanonicalHost(url);
        return url.Scheme == Uri.UriSchemeHttps &&
               (ServiceCatalog.IsHost(host, "hbomax.com") || ServiceCatalog.IsHost(host, "max.com")) &&
               url.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries)
                   .Any(x => x.Equals("show", StringComparison.OrdinalIgnoreCase) ||
                             x.Equals("shows", StringComparison.OrdinalIgnoreCase));
    }

    public async Task<HboMaxShowEpisodes> Read(Uri showUrl, CancellationToken cancellationToken)
    {
        if (!IsShowPage(showUrl))
        {
            return Failed($"'{showUrl}' is not a HBO Max show page.");
        }

        // The stored link may be a season page; season pages hang off the show page.
        var show = new Uri(SeasonSuffixRegex().Replace(showUrl.GetLeftPart(UriPartial.Path).TrimEnd('/'), ""));
        var client = httpClientFactory.CreateClient(nameof(HboMaxPageMetaDataExtractor));
        var (page, error) = await Fetch(client, show, cancellationToken);
        if (page is null)
        {
            return Failed(error!);
        }

        var seasons = HboMaxShowPageParser.Parse(page);
        if (seasons.Count == 0)
        {
            return Failed($"No seasons could be read from '{show}'.");
        }

        var episodes = new List<HboMaxListedEpisode>();
        var incomplete = new List<int>();
        foreach (var season in seasons)
        {
            var listed = season;
            if (listed.Episodes.Count == 0)
            {
                var (seasonPage, _) = await Fetch(client, new Uri($"{show}/s{season.SeasonNumber}"), cancellationToken);
                listed = (seasonPage is null ? [] : HboMaxShowPageParser.Parse(seasonPage))
                    .FirstOrDefault(x => x.SeasonNumber == season.SeasonNumber) ?? season;
            }

            var kept = 0;
            foreach (var episode in listed.Episodes)
            {
                // A link must stay on the site the show page was read from.
                if (Uri.TryCreate(show, episode.Path, out var url) && url.Host == show.Host &&
                    url.Scheme == Uri.UriSchemeHttps)
                {
                    episodes.Add(new HboMaxListedEpisode(season.SeasonNumber, episode.EpisodeNumber, episode.Title, url));
                    kept++;
                }
            }

            // Counted from the entries kept: a dropped entry must not leave its season looking complete.
            var expected = Math.Max(listed.ListedEntries, season.DeclaredEpisodes ?? 0);
            if (kept == 0 || kept < expected)
            {
                incomplete.Add(season.SeasonNumber);
            }
        }

        return new HboMaxShowEpisodes(episodes, incomplete);
    }

    private static HboMaxShowEpisodes Failed(string error) => new([], [], error);

    private static async Task<(string? Page, string? Error)> Fetch(
        HttpClient client, Uri url, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await client.GetAsync(url, cancellationToken);
            // The client follows redirects, so the address answered for is checked as well as the one asked for.
            var answered = response.RequestMessage?.RequestUri ?? url;
            if (!IsShowPage(answered))
            {
                return (null, $"'{url}' redirected to '{answered}', which is not a HBO Max show page.");
            }

            return response.StatusCode == HttpStatusCode.OK
                ? (await response.Content.ReadAsStringAsync(cancellationToken), null)
                : (null, $"'{url}' answered {(int)response.StatusCode}.");
        }
        catch (HttpRequestException exception)
        {
            return (null, $"'{url}' could not be read: {exception.Message}");
        }
    }

    [GeneratedRegex("/s[0-9]+$", RegexOptions.IgnoreCase)]
    private static partial Regex SeasonSuffixRegex();
}
