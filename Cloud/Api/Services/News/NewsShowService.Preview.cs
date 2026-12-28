using System.Text.Json;
using System.Text.Json.Nodes;
using Api.Models;
using RedditPodcastPoster.Models.Social;
using Api.Services.Catalogue;
using Api.Services.Episodes;
using Api.Services.YouTube;
using Microsoft.Extensions.Logging;
using RedditPodcastPoster.CloudflareRedirect.Models;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Models.Cosmos;
using RedditPodcastPoster.Models.News;
using RedditPodcastPoster.Persistence.Abstractions.FileKeys;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.PodcastServices.Updaters;
using RedditPodcastPoster.UrlSubmission.Services;
using Api.Dtos;

namespace Api.Services.News;

public partial class NewsShowService
{
    public async Task<NewsShowChangePreviewResponse?> PreviewUpdateAsync(
        NewsShowChangeRequestWrapper request,
        CancellationToken cancellationToken)
    {
        try
        {
            var show = await newsShowRepository.GetNewsShow(request.NewsShowId);
            if (show is null)
            {
                return new NewsShowChangePreviewResponse
                {
                    NewsShowId = request.NewsShowId, Error = "News show not found"
                };
            }

            var before = JsonSerializer.SerializeToNode(show)!.AsObject();
            if (await ApplyChange(show, request, cancellationToken) is { } refusal)
            {
                return new NewsShowChangePreviewResponse
                {
                    NewsShowId = show.Id,
                    Error = refusal.Message,
                    Code = refusal.Code,
                    ConflictingIds = refusal.ConflictingIds?.ToArray()
                };
            }

            var changes = Differences(before, JsonSerializer.SerializeToNode(show)!.AsObject());
            var reports = 0;
            if (request.Change.ChangesChildProjection)
            {
                await foreach (var _ in newsReportRepository
                                   .GetByNewsOrganisationId(
                                       show.NewsOrganisationId, report => report.NewsShowId == show.Id)
                                   .WithCancellation(cancellationToken))
                {
                    reports++;
                }
            }

            return new NewsShowChangePreviewResponse
            {
                NewsShowId = show.Id, WouldBeAccepted = true, Changes = changes, ReportsToRefresh = reports
            };
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "{method}: Failed to preview a change to news show '{showId}'.",
                nameof(PreviewUpdateAsync), request.NewsShowId);
            return null;
        }
    }

    private static NewsShowFieldChange[] Differences(JsonObject before, JsonObject after) =>
        before.Select(property => property.Key)
            .Union(after.Select(property => property.Key))
            .Where(key => !JsonNode.DeepEquals(before[key], after[key]))
            .Select(key => new NewsShowFieldChange
            {
                Field = key, Before = before[key]?.ToJsonString(), After = after[key]?.ToJsonString()
            })
            .ToArray();
}
