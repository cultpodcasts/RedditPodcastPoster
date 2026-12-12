using Microsoft.Extensions.Logging;
using HtmlAgilityPack;
using RedditPodcastPoster.EntitySearchIndexer.Services;
using RedditPodcastPoster.InternetArchive.Matching;
using RedditPodcastPoster.InternetArchive.Providers;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.PodcastServices.Abstractions;
using RedditPodcastPoster.PodcastServices.Abstractions.Models;
using RedditPodcastPoster.UrlSubmission;
using RedditPodcastPoster.UrlSubmission.Models;
using RedditPodcastPoster.UrlSubmission.Staging;
using RedditPodcastPoster.UrlSubmission.Submitters;

namespace SubmitUrl;

public class SubmitUrlProcessor(
    IUrlSubmitter urlSubmitter,
    IEpisodeRepository episodeRepository,
    IEpisodeSearchIndexerService episodeSearchIndexer,
    SubmitUrlStager submitUrlStager,
    HttpClient httpClient,
    IInternetArchivePlayListProvider internetArchivePlayListProvider,
    ILogger<SubmitUrlProcessor> logger)
{
    public async Task Process(SubmitUrlRequest request)
    {
        var episodeIds = (request.EpisodeIds ?? []).Where(id => id != Guid.Empty).Distinct().ToArray();
        if (episodeIds.Length > 0)
        {
            ValidateEpisodeIdMode(request);
        }
        else if (string.IsNullOrWhiteSpace(request.UrlOrFile))
        {
            throw new InvalidOperationException(
                "Provide a url/file positional argument, or one or more --episode-id values with -r.");
        }

        if (request.Stage)
        {
            submitUrlStager.Validate(request);
        }

        var indexOptions = new IndexingContext { SkipPodcastDiscovery = false };
        if (request.AllowExpensiveQueries)
        {
            indexOptions = indexOptions with
            {
                SkipExpensiveYouTubeQueries = false,
                SkipExpensiveSpotifyQueries = false
            };
        }

        string[] urls;
        if (episodeIds.Length > 0)
        {
            urls = await ResolveUrlsFromEpisodeIds(episodeIds);
        }
        else if (request.IsInternetArchivePlaylist &&
                 Uri.TryCreate(request.UrlOrFile, UriKind.Absolute, out var playlistUrl) &&
                 InternetArchiveUrlMatcher.IsInternetArchiveUrl(playlistUrl))
        {
            var pageResponse = await httpClient.GetAsync(playlistUrl);
            var document = new HtmlDocument();
            document.Load(await pageResponse.Content.ReadAsStreamAsync());
            var playlist = internetArchivePlayListProvider.GetPlayList(document);
            urls = playlist.Select(x => new Uri(playlistUrl, x.Orig).ToString()).ToArray();
        }
        else if (!request.SubmitUrlsInFile)
        {
            urls = [request.UrlOrFile!];
        }
        else
        {
            urls = await File.ReadAllLinesAsync(request.UrlOrFile!);
        }

        if (request.DryRun)
        {
            logger.LogWarning(
                "Dry-run: matching will run. Database and search-index writes are skipped.");
        }

        var updatedEpisodeIds = new List<Guid>();

        foreach (var url in urls)
        {
            if (request.Stage)
            {
                logger.LogInformation("Staging '{url}'.", url);
                var outcome = await submitUrlStager.Stage(
                    new Uri(url, UriKind.Absolute),
                    new SubmitOptions(
                        request.PodcastId,
                        request.MatchOtherServices,
                        true,
                        request.CreatePodcast,
                        request.PodcastName),
                    indexOptions,
                    CancellationToken.None);
                // Staged / AlreadyStaged / StagedByOther / Rejected: nothing was persisted. Immediate (enrich,
                // already-exists) was already persisted by the non-plan submit, so it gets the same post-submit
                // handling as a normal submit (identity-hold notice, search indexing).
                if (outcome.Kind == StageOutcomeKind.Immediate && outcome.ImmediateResult is { } immediate)
                {
                    HandleSubmitResult(url, immediate, updatedEpisodeIds);
                }

                continue;
            }

            logger.LogInformation("Ingesting '{url}'.", url);
            // -r / RefreshMeta: Program registers overwrite enricher via
            // AddUrlSubmission(useRefreshMetaEnricher); this flag only forces known-URL meta extract.
            var result = await urlSubmitter.Submit(
                new Uri(url, UriKind.Absolute),
                indexOptions,
                new SubmitOptions(
                    request.PodcastId,
                    request.MatchOtherServices,
                    !request.DryRun,
                    request.CreatePodcast,
                    request.PodcastName,
                    RefreshMeta: request.RefreshMeta));
            logger.LogInformation(result.ToString());
            HandleSubmitResult(url, result, updatedEpisodeIds);
        }

        updatedEpisodeIds = updatedEpisodeIds.Distinct().ToList();
        if (request.DryRun)
        {
            return;
        }

        if (!request.NoIndex && updatedEpisodeIds.Count > 0)
        {
            try
            {
                await episodeSearchIndexer.IndexEpisodes(updatedEpisodeIds, CancellationToken.None);
            }
            catch (Exception e)
            {
                logger.LogError(e, "Failure indexing changes.");
            }
        }
    }

    private void HandleSubmitResult(string url, SubmitResult result, List<Guid> updatedEpisodeIds)
    {
        if (SubmitUrlIdentityHoldNotice.From(result) is { } identityHoldNotice)
        {
            logger.LogWarning("{IdentityHoldNotice} url='{Url}'", identityHoldNotice, url);
        }

        if (SubmitUrlIndexableEpisodeId.From(result) is { } episodeId)
        {
            updatedEpisodeIds.Add(episodeId);
        }
    }

    private static void ValidateEpisodeIdMode(SubmitUrlRequest request) =>
        SubmitUrlEpisodeIdModeValidator.EnsureValid(
            request.RefreshMeta,
            request.SubmitUrlsInFile,
            request.IsInternetArchivePlaylist,
            request.CreatePodcast,
            request.UrlOrFile);

    private async Task<string[]> ResolveUrlsFromEpisodeIds(Guid[] episodeIds)
    {
        var urls = new List<string>(episodeIds.Length);
        foreach (var episodeId in episodeIds)
        {
            var episode = await episodeRepository.GetBy(e => e.Id == episodeId);
            if (episode is null)
            {
                throw new InvalidOperationException($"Episode '{episodeId}' was not found.");
            }

            if (!SubmitUrlStreamingUrlResolver.TryGetUrl(episode, out var url))
            {
                throw new InvalidOperationException(
                    $"Episode '{episodeId}' has no streaming services.*.url to refresh from " +
                    "(Spotify/Apple/YouTube alone are not used).");
            }

            logger.LogInformation(
                "Resolved episode '{EpisodeId}' ({PodcastName}) to streaming URL '{Url}'.",
                episodeId,
                episode.PodcastName,
                url);
            urls.Add(url.ToString());
        }

        return urls.ToArray();
    }
}
