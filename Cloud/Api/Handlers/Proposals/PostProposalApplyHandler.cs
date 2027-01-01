using System.Net;
using Api.Dtos;
using Api.Models;
using Api.Services.Discovery;
using Api.Services.Episodes;
using Api.Services.Proposals;
using Microsoft.Azure.Functions.Worker.Http;
using Microsoft.Extensions.Logging;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using Podcast = RedditPodcastPoster.Models.Podcasts.Podcast;

namespace Api.Handlers.Proposals;

/// <summary>
/// Applies an approved episode edit proposal for an approver without <c>curate</c> (cultpodcasts/Api#603). The id is all
/// that is taken from the caller. The api Worker records the outcome from the status: 202 written; 409 with
/// <c>status: stale</c> the episode moved; 422 the update was refused; 400, 401, 403, 404 or any other 409 nothing was
/// written and the proposal waits again; anything else is unknown.
/// </summary>
public class PostProposalApplyHandler(
    IProposalReader proposalReader,
    IPodcastRepository podcastRepository,
    IEpisodeUpdateService episodeUpdateService,
    ILogger<PostProposalApplyHandler> logger) : IPostProposalApplyHandler
{
    private const string EpisodeType = "episode";

    public async Task<HttpResponseData> Handle(IHandlerContext ctx, Guid proposalId, CancellationToken c)
    {
        // The token's own permissions only: hosting:UserRoles does not make an approver.
        var isAdmin = ctx.HasScope(DiscoveryPermissions.Admin);
        if (string.IsNullOrEmpty(ctx.Subject) ||
            ctx.IsMachine ||
            ctx.HasScope(DiscoveryPermissions.CurateSupervised) ||
            !(isAdmin || ctx.HasScope(DiscoveryPermissions.Supervise)))
        {
            return await Refuse(ctx, proposalId, HttpStatusCode.Forbidden, "You may not apply proposals.", c);
        }

        var read = await proposalReader.Read(proposalId, c);
        if (read.Status == ProposalReadStatus.NotFound)
        {
            return await Refuse(ctx, proposalId, HttpStatusCode.NotFound, "Proposal not found.", c);
        }

        if (read is not { Status: ProposalReadStatus.Found, Proposal: { } proposal })
        {
            return await NothingWritten(ctx, proposalId, "The proposal could not be read.", c);
        }

        if (!string.Equals(proposal.ClaimedBy, ctx.Subject, StringComparison.Ordinal) ||
            !(isAdmin || MaySupervise(ctx.Subject, proposal)))
        {
            return await Refuse(
                ctx, proposalId, HttpStatusCode.Forbidden, "You may not apply this proposal.", c);
        }

        var changes = EpisodeProposalChanges.Parse(proposal.Changes);
        if (proposal.Type != EpisodeType || changes is null)
        {
            return await Refuse(
                ctx, proposalId, HttpStatusCode.BadRequest, "The proposal is not one that can be applied.", c);
        }

        Podcast? podcast;
        try
        {
            podcast = await podcastRepository.GetPodcast(proposal.PodcastId);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "EpisodeProposalApply: reading the podcast of proposal {ProposalId} failed.",
                proposalId);
            return await NothingWritten(ctx, proposalId, "The episode could not be read.", c);
        }

        if (podcast is null)
        {
            return await Refuse(ctx, proposalId, HttpStatusCode.NotFound, "Episode not found.", c);
        }

        IReadOnlyDictionary<string, object>? moved = null;
        var result = await episodeUpdateService.UpdateIfAsync(
            podcast,
            proposal.EpisodeId,
            changes.ToChangeRequest(),
            episode =>
            {
                moved = changes.IsUnmoved(episode) ? null : changes.CurrentValues(episode);
                return moved is null;
            },
            c);

        switch (result.Status)
        {
            case EpisodeUpdateStatus.Accepted:
                logger.LogWarning("EpisodeProposalApply: proposal {ProposalId} applied to episode {EpisodeId}.",
                    proposalId, proposal.EpisodeId);
                return ctx.Accepted();
            case EpisodeUpdateStatus.Conflict:
                logger.LogWarning("EpisodeProposalApply: proposal {ProposalId} is stale; nothing written.",
                    proposalId);
                return await ctx.Conflict(new { status = "stale", current = moved }, c);
            case EpisodeUpdateStatus.NotFound:
                return await Refuse(ctx, proposalId, HttpStatusCode.NotFound, "Episode not found.", c);
            case EpisodeUpdateStatus.BadRequest:
                return await Refuse(ctx, proposalId, HttpStatusCode.UnprocessableEntity, result.Message!, c);
            case EpisodeUpdateStatus.NotWritten:
                return await NothingWritten(ctx, proposalId, "The episode could not be updated.", c);
            default:
                return await ctx.InternalError(ApiErrorResponse.Failure("Unable to update episode"), c);
        }
    }

    /// <summary>Discovery's supervisor rule, for a caller who holds <c>supervise</c>.</summary>
    private static bool MaySupervise(string subject, ClaimedProposal proposal) =>
        !string.IsNullOrEmpty(proposal.Submitter) &&
        !string.Equals(subject, proposal.Submitter, StringComparison.Ordinal) &&
        (proposal.Supervisors is null || proposal.Supervisors.Contains(subject, StringComparer.Ordinal));

    /// <summary>A 409 without a <c>status</c>: the proposal waits again.</summary>
    private Task<HttpResponseData> NothingWritten(
        IHandlerContext ctx, Guid proposalId, string message, CancellationToken c) =>
        Refuse(ctx, proposalId, HttpStatusCode.Conflict, message, c);

    private Task<HttpResponseData> Refuse(
        IHandlerContext ctx, Guid proposalId, HttpStatusCode status, string message, CancellationToken c)
    {
        logger.LogWarning("EpisodeProposalApply: proposal {ProposalId} not applied ({StatusCode}): {Reason}",
            proposalId, (int)status, message);
        return ctx.Json(status, ApiErrorResponse.Failure(message), c);
    }
}
