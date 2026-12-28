using Api.Models;
using Api.Services.Catalogue;
using Microsoft.Extensions.Logging;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;

namespace Api.Services.Episodes;

/// <summary>
/// Look-only trial run of "Move to news" (cultpodcasts/Api#501, Api#412 D2): the write route's read-only checks
/// (<see cref="EpisodeNewsMoveChecks"/>) and nothing else. No organisation, report or file key is created.
/// </summary>
public class EpisodeNewsMovePreviewService(
    IPodcastRepository podcastRepository,
    IEpisodeRepository episodeRepository,
    INewsOrganisationRepository newsOrganisationRepository,
    INewsReportRepository newsReportRepository,
    ITvShowEpisodeRepository tvShowEpisodeRepository,
    IFilmRepository filmRepository,
    ICatalogueNameRedirectGuard nameRedirectGuard,
    TimeProvider timeProvider,
    ILogger<EpisodeNewsMovePreviewService> logger) : IEpisodeNewsMovePreviewService
{
    /// <summary>An episode released this recently is still being looked for by the Indexer (#1068).</summary>
    public static readonly TimeSpan RecentRelease = TimeSpan.FromDays(3);

    public async Task<EpisodeNewsMovePreview> PreviewAsync(
        EpisodeNewsMoveCommand command,
        CancellationToken cancellationToken)
    {
        var request = command.Request;
        if (EpisodeNewsMoveChecks.Validate(request) is { } invalid)
        {
            return new EpisodeNewsMovePreview(EpisodeNewsMovePreviewStatus.BadRequest, command, Error: invalid.Error);
        }

        try
        {
            if (await podcastRepository.GetPodcast(command.PodcastId) is not { } podcast)
            {
                return Refused(command, EpisodeNewsMoveChecks.PodcastNotFound());
            }

            var (existing, stop) = await EpisodeNewsMoveChecks.MatchOrganisation(
                request, newsOrganisationRepository, nameRedirectGuard, logger, cancellationToken);
            if (stop is not null)
            {
                return Refused(command, stop);
            }

            var plan = await EpisodeNewsMoveChecks.Plan(
                podcast.Id, [command.EpisodeId], existing?.Id, episodeRepository, newsReportRepository,
                tvShowEpisodeRepository, filmRepository, cancellationToken);

            var warnings = new List<string>();
            if (existing is not null && request.CreateOrganisation)
            {
                warnings.Add(
                    "A news organisation with this name already exists. The episode would join it and the publisher would not be applied");
            }

            if (plan.Refusal is null)
            {
                if (plan.ToMove.Any(episode => timeProvider.GetUtcNow().UtcDateTime - episode.ReleaseUtc < RecentRelease))
                {
                    warnings.Add(
                        "Released in the last 3 days. The Indexer skips a link the news report holds (#1068), but a copy with a different link could be added to the podcast again");
                }

                if (plan.ToMove.Any(episode => episode.Removed))
                {
                    warnings.Add("The episode is removed. It would move as a removed report and leave search");
                }
            }

            return new EpisodeNewsMovePreview(
                EpisodeNewsMovePreviewStatus.Planned,
                command,
                existing?.Id,
                existing?.Name.Trim() ?? request.NewsOrganisationName!.Trim(),
                existing is null && plan.Refusal is null,
                plan,
                Warnings: warnings);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "{method}: Failed to preview moving episode '{episodeId}' of podcast '{podcastId}' to news.",
                nameof(PreviewAsync), command.EpisodeId, command.PodcastId);
            return new EpisodeNewsMovePreview(EpisodeNewsMovePreviewStatus.Failed, command);
        }
    }

    private static EpisodeNewsMovePreview Refused(EpisodeNewsMoveCommand command, EpisodeNewsMoveResult refusal) =>
        new(EpisodeNewsMovePreviewStatus.Planned, command, Refusal: refusal);
}
