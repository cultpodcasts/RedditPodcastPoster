using Microsoft.Extensions.Logging;
using RedditPodcastPoster.BBC.Catalogue;
using RedditPodcastPoster.Episodes.Matching;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.PodcastServices.Abstractions.Enriching;
using RedditPodcastPoster.PodcastServices.Abstractions.Models;

namespace RedditPodcastPoster.BBC.Enrichers;

public class BbcSoundsEpisodeEnricher(
    IBbcSoundsRssCatalogue bbcSoundsRssCatalogue,
    IEpisodePlatformMatcher platformMatcher,
    ILogger<BbcSoundsEpisodeEnricher> logger) : IBbcSoundsEpisodeEnricher
{
    private readonly Dictionary<string, IReadOnlyList<BbcSoundsRssItem>?> _rssCache =
        new(StringComparer.OrdinalIgnoreCase);

    public async Task Enrich(
        EnrichmentRequest request,
        IndexingContext indexingContext,
        EnrichmentContext enrichmentContext)
    {
        if (!request.Podcast.HasBbcSoundsBrand())
        {
            return;
        }

        if (EpisodeServicePresence.HasUrl(request.Episode, StreamingService.BbcSounds))
        {
            return;
        }

        var brandPid = request.Podcast.BbcSoundsBrandPid!.Trim();
        var items = await GetCachedItemsAsync(brandPid);
        if (items is null)
        {
            return;
        }

        if (items.Count == 0)
        {
            logger.LogWarning(
                "BBC Sounds RSS for brand pid '{BrandPid}' returned no usable items; skipping Sounds enrich for episode '{EpisodeId}'.",
                brandPid,
                request.Episode.Id);
            return;
        }

        var probe = new Episode
        {
            Title = request.Episode.Title,
            Length = request.Episode.Length,
            ReleaseUtc = request.Episode.ReleaseUtc
        };

        var matches = items
            .Where(item =>
                EpisodeTitleMatch.EqualsOrContains(item.Title, probe.Title) &&
                platformMatcher.CatalogueReleaseMatches(probe, ToCandidate(item), request.Podcast))
            .ToList();

        if (matches.Count == 0)
        {
            return;
        }

        if (matches.Count > 1)
        {
            logger.LogWarning(
                "BBC Sounds enrich ambiguous: episode-id='{EpisodeId}' title='{Title}' brand-pid='{BrandPid}' match-count={MatchCount}; not attaching.",
                request.Episode.Id,
                request.Episode.Title,
                brandPid,
                matches.Count);
            return;
        }

        var match = matches[0];
        var playUrl = match.PlayUrl;
        var alreadyAssigned = request.Episodes.Any(other =>
            !ReferenceEquals(other, request.Episode) &&
            EpisodeServicePresence.TryGetUrl(other, StreamingService.BbcSounds) is { } existing &&
            Uri.Compare(
                existing,
                playUrl,
                UriComponents.Scheme | UriComponents.Host | UriComponents.Path,
                UriFormat.UriEscaped,
                StringComparison.OrdinalIgnoreCase) == 0);

        if (alreadyAssigned)
        {
            logger.LogWarning(
                "BBC Sounds play URL '{PlayUrl}' already attached to another episode; skipping attach for episode '{EpisodeId}'.",
                playUrl,
                request.Episode.Id);
            return;
        }

        EpisodeServicePresence.Upsert(request.Episode, StreamingService.BbcSounds, playUrl, null);
        enrichmentContext.BbcSounds = playUrl;
        logger.LogInformation(
            "BBC Sounds enrich attached play URL '{PlayUrl}' (programme pid '{ProgrammePid}') to episode '{EpisodeId}'.",
            playUrl,
            match.ProgrammePid,
            request.Episode.Id);
    }

    private async Task<IReadOnlyList<BbcSoundsRssItem>?> GetCachedItemsAsync(string brandPid)
    {
        if (_rssCache.TryGetValue(brandPid, out var cached))
        {
            return cached;
        }

        var items = await bbcSoundsRssCatalogue.GetItemsAsync(brandPid);
        _rssCache[brandPid] = items;
        return items;
    }

    private static Episode ToCandidate(BbcSoundsRssItem item) =>
        new()
        {
            Title = item.Title,
            ReleaseUtc = item.ReleaseUtc
        };
}
