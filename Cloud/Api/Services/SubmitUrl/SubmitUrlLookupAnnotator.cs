using Api.Dtos;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RedditPodcastPoster.Models.StagedSubmissions;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.PodcastServices.Abstractions.Models;
using RedditPodcastPoster.UrlSubmission.Models;
using RedditPodcastPoster.UrlSubmission.Services;
using RedditPodcastPoster.UrlSubmission.Staging;

namespace Api.Services.SubmitUrl;

/// <summary>The caller of a submit lookup: who they are and whether they may read any staged item (curate or supervise, never curate:supervised).</summary>
public sealed record SubmitUrlLookupCaller(string? Subject, bool IsCurator);

/// <summary>The optional lookup fields behind <c>submitStaging:Enabled</c> (#1813 PR B); both null when off.</summary>
public readonly record struct SubmitUrlLookupAnnotations(
    SubmitUrlLookupStagedDto? Staged,
    SubmitUrlLookupOwnerDto? Owner);

/// <summary>
/// Adds the <c>staged</c> and <c>owner</c> fields to a submit lookup (#1813 PR B / #1851). A query: it reads, never writes.
/// </summary>
public interface ISubmitUrlLookupAnnotator
{
    Task<SubmitUrlLookupAnnotations> Annotate(
        Uri url,
        UrlMembershipLookupResult lookup,
        SubmitUrlLookupCaller caller,
        CancellationToken cancellationToken);
}

public class SubmitUrlLookupAnnotator(
    IOptions<SubmitStagingOptions> submitStagingOptions,
    IStagedSubmissionRepository stagedSubmissions,
    IEpisodeUrlRouter episodeUrlRouter,
    ILogger<SubmitUrlLookupAnnotator> logger) : ISubmitUrlLookupAnnotator
{
    public async Task<SubmitUrlLookupAnnotations> Annotate(
        Uri url,
        UrlMembershipLookupResult lookup,
        SubmitUrlLookupCaller caller,
        CancellationToken cancellationToken)
    {
        // Flag off: the response is exactly today's and neither the repository nor the router is touched.
        if (!submitStagingOptions.Value.Enabled)
        {
            return default;
        }

        var staged = lookup.Rejected ? null : await FindStaged(url, caller, cancellationToken);
        var owner = await FindOwner(url, lookup, cancellationToken);
        return new SubmitUrlLookupAnnotations(staged, owner);
    }

    private async Task<SubmitUrlLookupStagedDto?> FindStaged(
        Uri url,
        SubmitUrlLookupCaller caller,
        CancellationToken cancellationToken)
    {
        var normalised = StagedSubmissionUrlNormaliser.Normalise(url);
        await foreach (var item in stagedSubmissions.GetActiveByNormalisedUrl(normalised, cancellationToken))
        {
            if (!CanRead(caller, item))
            {
                continue;
            }

            return new SubmitUrlLookupStagedDto { Id = item.Id, Kind = item.Guess?.Kind.ToString() };
        }

        return null;
    }

    /// <summary>Same visibility as GET staged: a curator reads any item; anyone else only their own (non-blank subject).</summary>
    private static bool CanRead(SubmitUrlLookupCaller caller, StagedSubmission item) =>
        caller.IsCurator
        || (!string.IsNullOrEmpty(caller.Subject)
            && string.Equals(item.Submitter.Subject, caller.Subject, StringComparison.Ordinal));

    private async Task<SubmitUrlLookupOwnerDto?> FindOwner(
        Uri url,
        UrlMembershipLookupResult lookup,
        CancellationToken cancellationToken)
    {
        if (lookup.Known || lookup.Ambiguous || lookup.Rejected || !EpisodeUrlRouter.IsPodcastPlatformUrl(url))
        {
            return null;
        }

        try
        {
            var route = await episodeUrlRouter.RouteByOwner(
                url,
                new IndexingContext
                {
                    SkipPodcastDiscovery = false,
                    SkipExpensiveYouTubeQueries = false,
                    SkipExpensiveSpotifyQueries = false
                });
            if (route.Podcast is not null || route.Parent is not null || route.Owner is not { } owner)
            {
                return null;
            }

            var ids = owner.Ids;
            if (ids.IsEmpty)
            {
                return null;
            }

            return new SubmitUrlLookupOwnerDto
            {
                // Only a YouTube channel title is derived; Spotify and Apple owners have no title (Jon, 2026-12-16).
                Title = ids.YouTubeChannelTitle,
                Ids = new SubmitUrlLookupOwnerIdsDto
                {
                    SpotifyShowId = ids.SpotifyShowId,
                    ApplePodcastId = ids.ApplePodcastId,
                    YouTubeChannelId = ids.YouTubeChannelId
                }
            };
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            // The owner lookup calls provider APIs and can fail; the lookup itself must still answer.
            // The "SubmitLookupOwnerFailed:" prefix is stable: App Insights keys off it.
            logger.LogWarning(ex, "SubmitLookupOwnerFailed: could not derive the owner of '{Url}'; omitting owner.", url);
            return null;
        }
    }
}
