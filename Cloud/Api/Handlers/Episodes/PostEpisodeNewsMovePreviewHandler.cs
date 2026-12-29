using Api.Dtos;
using Api.Models;
using Api.Services.Episodes;
using Microsoft.Azure.Functions.Worker.Http;

namespace Api.Handlers.Episodes;

/// <summary>
/// POST episode/{podcastId}/{episodeId}/news/preview. A query: 200 with the plan (also when the write would refuse
/// it), 400 for an invalid body, 500 when the reads failed.
/// </summary>
public class PostEpisodeNewsMovePreviewHandler(IEpisodeNewsMovePreviewService previewService)
    : IPostEpisodeNewsMovePreviewHandler
{
    public async Task<HttpResponseData> Handle(
        IHandlerContext ctx,
        EpisodeNewsMoveCommand command,
        CancellationToken cancellationToken)
    {
        var preview = await previewService.PreviewAsync(command, cancellationToken);
        return preview.Status switch
        {
            EpisodeNewsMovePreviewStatus.Planned => await ctx.Ok(ToDto(preview), cancellationToken),
            EpisodeNewsMovePreviewStatus.BadRequest =>
                await ctx.BadRequest(ApiErrorResponse.Failure(preview.Error ?? "Invalid request"), cancellationToken),
            _ => await ctx.InternalError(ApiErrorResponse.Failure("Unable to preview the move"), cancellationToken)
        };
    }

    private static EpisodeNewsMovePreviewResponse ToDto(EpisodeNewsMovePreview preview)
    {
        var error = preview.Refusal?.Error ?? preview.Plan?.Refusal;
        var episode = error is null ? preview.Plan?.ToMove.SingleOrDefault() : null;
        return new EpisodeNewsMovePreviewResponse
        {
            WouldBeAccepted = error is null,
            PodcastId = preview.Command.PodcastId,
            EpisodeId = preview.Command.EpisodeId,
            NewsOrganisationId = preview.NewsOrganisationId,
            NewsOrganisationName = preview.NewsOrganisationName,
            WouldCreateOrganisation = preview.WouldCreateOrganisation,
            AlreadyMoved = preview.Plan?.AlreadyMoved.Count > 0,
            Episode = episode is null
                ? null
                : new EpisodeNewsMovePreviewEpisode
                {
                    Title = episode.Title,
                    Release = episode.ReleaseUtc,
                    Removed = episode.Removed,
                    Ignored = episode.Ignored
                },
            Warnings = [.. preview.Warnings ?? []],
            Error = error,
            Retryable = preview.Refusal?.Retryable == true ? true : null,
            RedirectKey = preview.Refusal?.RedirectKey,
            RedirectTarget = preview.Refusal?.RedirectTarget
        };
    }
}
