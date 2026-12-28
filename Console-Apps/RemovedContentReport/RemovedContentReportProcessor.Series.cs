using System.Linq.Expressions;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Models.Cosmos;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.Models.Services;
using RedditPodcastPoster.Models.YouTube;
using RedditPodcastPoster.PodcastServices.Apple.Resolvers;
using RedditPodcastPoster.PodcastServices.Spotify.Resolvers;

namespace RemovedContentReport;

/// <summary>Resolves the series named by the request and loads its items. Reads only.</summary>
public partial class RemovedContentReportProcessor
{
    private async Task<RemovedContentSeries?> ResolveSeries(
        RemovedContentReportRequest request, TextWriter output, CancellationToken cancellationToken)
    {
        var type = RemovedContentSeriesType.Podcast;
        if (!string.IsNullOrWhiteSpace(request.Type) && !TryParseType(request.Type, out type))
        {
            await output.WriteLineAsync(
                $"Unknown --type '{request.Type}'. Use podcast, tv-show, news-organisation or news-show.");
            return null;
        }

        var usesPodcastSelector = request.PodcastId is not null || !string.IsNullOrWhiteSpace(request.Podcast);
        if (type != RemovedContentSeriesType.Podcast && usesPodcastSelector)
        {
            await output.WriteLineAsync("--podcast and --podcast-id are for --type podcast; use --name or --id.");
            return null;
        }

        var id = request.PodcastId ?? request.Id;
        var name = (request.Podcast ?? request.Name)?.Trim();
        if (id is null && string.IsNullOrWhiteSpace(name))
        {
            await output.WriteLineAsync("Give --id or --name (for a podcast, --podcast-id or --podcast also work).");
            return null;
        }

        switch (type)
        {
            case RemovedContentSeriesType.TvShow:
                var show = await Find(id, name, tvShowRepository.GetTvShow,
                    (n, key) => tvShowRepository.GetAllBy(x => x.Name == n || x.FileKey == n || x.FileKey == key),
                    "TV show", output, cancellationToken);
                if (show is null)
                {
                    return null;
                }

                var tvEpisodes = await tvShowEpisodeRepository.GetByTvShowId(show.Id).ToListAsync(cancellationToken);
                return Series("TV show", "tvShow.Removed", show, tvEpisodes.Where(x => !x.Removed).Select(ToItem));

            case RemovedContentSeriesType.NewsOrganisation:
                var organisation = await Find(id, name, newsOrganisationRepository.GetNewsOrganisation,
                    (n, key) => newsOrganisationRepository.GetAllBy(x => x.Name == n || x.FileKey == n || x.FileKey == key),
                    "news organisation", output, cancellationToken);
                if (organisation is null)
                {
                    return null;
                }

                var reports = await newsReportRepository.GetByNewsOrganisationId(organisation.Id)
                    .ToListAsync(cancellationToken);
                return Series("News organisation", "newsOrganisation.Removed", organisation,
                    reports.Where(x => !x.Removed).Select(ToItem));

            case RemovedContentSeriesType.NewsShow:
                var newsShow = await Find(id, name, newsShowRepository.GetNewsShow,
                    (n, key) => newsShowRepository.GetAllBy(x => x.Name == n || x.FileKey == n || x.FileKey == key),
                    "news show", output, cancellationToken);
                if (newsShow is null)
                {
                    return null;
                }

                var newsShowId = newsShow.Id;
                var showReports = await newsReportRepository
                    .GetByNewsOrganisationId(newsShow.NewsOrganisationId, x => x.NewsShowId == newsShowId)
                    .ToListAsync(cancellationToken);
                return Series("News show", "newsShow.Removed", newsShow,
                    showReports.Where(x => !x.Removed).Select(ToItem));

            default:
                var podcast = await Find(id, name, podcastRepository.GetPodcast,
                    (n, key) => podcastRepository.GetAllBy(x => x.Name == n || x.FileKey == n || x.FileKey == key),
                    "podcast", output, cancellationToken);
                if (podcast is null)
                {
                    return null;
                }

                var episodes = await episodeRepository.GetByPodcastId(podcast.Id, x => !x.Removed)
                    .ToListAsync(cancellationToken);
                return new RemovedContentSeries("Podcast", "podcast.Removed", podcast.Id, podcast.Name,
                    podcast.Removed == true, episodes.Select(ToItem).ToArray());
        }
    }

    private static RemovedContentSeries Series(
        string label, string removedFlag, Publisher parent, IEnumerable<CheckedItem> items) =>
        new(label, removedFlag, parent.Id, parent.Name, parent.Removed == true, items.ToArray());

    /// <summary>Accepts the CLI spelling (<c>tv-show</c>) and the enum name (<c>TvShow</c>), in any case.</summary>
    private static bool TryParseType(string value, out RemovedContentSeriesType type)
    {
        var compact = value.Trim().Replace("-", string.Empty);
        foreach (var candidate in Enum.GetValues<RemovedContentSeriesType>())
        {
            if (string.Equals(candidate.ToString(), compact, StringComparison.OrdinalIgnoreCase))
            {
                type = candidate;
                return true;
            }
        }

        type = RemovedContentSeriesType.Podcast;
        return false;
    }

    private static async Task<T?> Find<T>(
        Guid? id,
        string? name,
        Func<Guid, Task<T?>> byId,
        Func<string, string, IAsyncEnumerable<T>> byName,
        string label,
        TextWriter output,
        CancellationToken cancellationToken) where T : class
    {
        if (id is { } seriesId)
        {
            var found = await byId(seriesId);
            if (found is null)
            {
                await output.WriteLineAsync($"No {label} with id {seriesId}.");
            }

            return found;
        }

        var matches = await byName(name!, FileKeyFactory.GetFileKey(name!)).ToListAsync(cancellationToken);
        if (matches.Count == 1)
        {
            return matches[0];
        }

        await output.WriteLineAsync(matches.Count == 0
            ? $"No {label} named or keyed '{name}'."
            : $"'{name}' matches {matches.Count} {label}s; use --id: " +
              string.Join(", ", matches.Select(Describe)));
        return null;
    }

    private static string Describe<T>(T series) => series switch
    {
        Podcast podcast => $"{podcast.Name} ({podcast.Id})",
        Publisher publisher => $"{publisher.Name} ({publisher.Id})",
        _ => series?.ToString() ?? string.Empty
    };

    private static CheckedItem ToItem(Episode episode) => ToItem(
        episode,
        EpisodeServicePresence.YouTubeEpisodeId(episode),
        EpisodeServicePresence.SpotifyEpisodeId(episode),
        EpisodeServicePresence.AppleEpisodeId(episode));

    /// <summary>Catalogue playables hold links, not Spotify or Apple ids.</summary>
    private static CheckedItem ToItem<T>(T item) where T : Playable, ICatalogueYouTubeItem =>
        ToItem(item, item.YouTubeId ?? ExtractYouTubeId(item), ExtractSpotifyId(item), ExtractAppleId(item));

    private static string? ExtractSpotifyId(Playable item) =>
        Link(item, ServiceKeys.Spotify)?.Url is { } url && SpotifyIdResolver.GetEpisodeId(url) is { Length: > 0 } id
            ? id
            : null;

    private static long? ExtractAppleId(Playable item) =>
        Link(item, ServiceKeys.Apple)?.Url is { } url ? AppleIdResolver.GetEpisodeId(url) : null;

    private static string? ExtractYouTubeId(Playable item) =>
        Link(item, ServiceKeys.YouTube)?.Url is { } url ? YouTubeIdResolver.Extract(url) : null;

    private static ServiceLink? Link(Playable item, string key) =>
        item.Services is not null && item.Services.TryGetValue(key, out var link) ? link : null;

    private static CheckedItem ToItem(Playable item, string? primaryYouTubeId, string? spotifyId, long? appleId)
    {
        // The stored id and the linked video can drift apart; ask about both, so a video that still plays counts.
        var youTubeIds = new[] { primaryYouTubeId, ExtractYouTubeId(item) }
            .Concat((item.AdditionalYouTube ?? []).Select(a => a.YouTubeId))
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Select(x => x!)
            .Distinct(StringComparer.Ordinal)
            .ToList();

        var others = (item.Services ?? [])
            .Where(s => s.Value?.Url is not null && s.Key != ServiceKeys.Spotify && s.Key != ServiceKeys.Apple &&
                        (s.Key != ServiceKeys.YouTube ||
                         (string.IsNullOrWhiteSpace(primaryYouTubeId) && string.IsNullOrWhiteSpace(ExtractYouTubeId(item)))))
            .Select(s => s.Key)
            .Order(StringComparer.Ordinal)
            .ToArray();

        return new CheckedItem(
            item.Id,
            item.Title,
            item.ReleaseSort,
            youTubeIds,
            spotifyId is not null || Link(item, ServiceKeys.Spotify)?.Url is not null,
            appleId is not null || Link(item, ServiceKeys.Apple)?.Url is not null,
            spotifyId,
            appleId,
            others,
            Link(item, ServiceKeys.YouTube)?.Image);
    }
}
