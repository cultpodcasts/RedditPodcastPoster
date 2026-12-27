using System.Collections.Concurrent;
using Api.Models;
using Microsoft.Extensions.Logging;
using Api.Services.Catalogue;
using RedditPodcastPoster.EntitySearchIndexer;
using RedditPodcastPoster.EntitySearchIndexer.D1Search;
using RedditPodcastPoster.EntitySearchIndexer.Extensions;
using RedditPodcastPoster.EntitySearchIndexer.Services;
using RedditPodcastPoster.Models.News;
using RedditPodcastPoster.Persistence.Abstractions;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.PodcastServices.Updaters;
using Api.Dtos;

namespace Api.Services.News;

public partial class NewsReportNewsShowMoveService
{
    public async Task<NewsReportNewsShowMovePreviewResponse?> PreviewAsync(
        NewsReportNewsShowMoveCommand command,
        CancellationToken cancellationToken)
    {
        try
        {
            var requestedIds = command.ReportIds.Distinct().ToList();
            var (show, _, refusal) = await ResolveTarget(command.TargetNewsShowId!.Value);
            if (refusal is not null)
            {
                return new NewsReportNewsShowMovePreviewResponse
                {
                    NewsShowId = command.TargetNewsShowId.Value, NewsShowName = show?.Name.Trim(), Error = refusal.Error
                };
            }

            var reports = await NewsReportShowClearChecks.FindReports(
                requestedIds, newsReportRepository, cancellationToken);
            var others = await NewsReportShowClearChecks.FindOtherPlayables(
                requestedIds, tvShowEpisodeRepository, filmRepository, cancellationToken);
            var (notFound, conflicts, alreadyMoved, sameOrg, crossOrg) =
                Classify(requestedIds, reports, others, show!);
            conflicts.AddRange(await DuplicateVideosInTargetShow(show!, [.. sameOrg, .. crossOrg], cancellationToken));

            foreach (var group in crossOrg.GroupBy(report => report.NewsOrganisationId))
            {
                var (missing, refused) = await organisationMoveService.CheckAsync(
                    group.Key, show!.NewsOrganisationId, group.Select(report => report.Id).ToList(),
                    cancellationToken);
                notFound.AddRange(missing.Except(notFound).ToList());
                conflicts.AddRange(refused.Except(conflicts).ToList());
            }

            var blocked = notFound.Concat(conflicts).ToHashSet();
            var accepted = blocked.Count == 0;
            var changing = crossOrg.Select(report => report.Id).Where(id => !blocked.Contains(id)).ToArray();
            return new NewsReportNewsShowMovePreviewResponse
            {
                NewsShowId = show!.Id,
                NewsShowName = show.Name.Trim(),
                WouldBeAccepted = accepted,
                Error = accepted ? null : "Some report ids cannot be moved, so the write would move nothing",
                ReportIdsToMove = sameOrg.Select(report => report.Id).Where(id => !blocked.Contains(id))
                    .Concat(changing).ToArray(),
                ReportIdsChangingOrganisation = changing,
                AlreadyMovedReportIds = alreadyMoved.ToArray(),
                NotFoundReportIds = notFound.ToArray(),
                ConflictReportIds = conflicts.Distinct().ToArray()
            };
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "{method}: Failed to preview moving reports to news show '{showId}'.",
                nameof(PreviewAsync), command.TargetNewsShowId);
            return null;
        }
    }
}
