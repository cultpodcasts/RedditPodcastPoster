using Api.Models;
using Api.Services.Catalogue;
using Microsoft.Extensions.Logging;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;

namespace Api.Services.News;

/// <summary>
/// Look-only trial run of creating a news show (cultpodcasts/Api#501, Api#412 D2): the write route's read-only checks
/// (<see cref="NewsShowCreateChecks"/>) and nothing else. It takes no indexing lease, so it does not predict the
/// write route's transient "being indexed" refusal.
/// </summary>
public class NewsShowCreatePreviewService(
    INewsOrganisationRepository newsOrganisationRepository,
    INewsShowRepository newsShowRepository,
    ICatalogueNameRedirectGuard redirectGuard,
    ILogger<NewsShowCreatePreviewService> logger) : INewsShowCreatePreviewService
{
    public async Task<NewsShowCreateResult> PreviewAsync(
        NewsShowCreateCommand command,
        CancellationToken cancellationToken)
    {
        if (NewsShowCreateChecks.Validate(command) is { } invalid)
        {
            return invalid;
        }

        try
        {
            var name = command.Name!.Trim();
            var (organisation, stop) = await NewsShowCreateChecks.Check(
                command, name, newsOrganisationRepository, newsShowRepository, redirectGuard, logger,
                cancellationToken);
            return organisation is null
                ? stop!
                : new NewsShowCreateResult(
                    NewsShowCreateStatus.Accepted,
                    Name: name,
                    NewsOrganisationId: organisation.Id,
                    NewsOrganisationName: organisation.Name);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "{method}: Failed to preview creating news show '{name}'.",
                nameof(PreviewAsync), command.Name);
            return new NewsShowCreateResult(NewsShowCreateStatus.Failed);
        }
    }
}
