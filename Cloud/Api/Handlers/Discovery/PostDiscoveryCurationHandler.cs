using System.Net;
using Microsoft.Azure.Functions.Worker.Http;
using Microsoft.Extensions.Logging;
using Api.Dtos;
using Api.Dtos.Extensions;
using Api.Models;
using Api.Services.Discovery;
using Microsoft.Extensions.Options;
using RedditPodcastPoster.Models.StagedSubmissions;
using RedditPodcastPoster.UrlSubmission.Staging;

namespace Api.Handlers.Discovery;

public class PostDiscoveryCurationHandler(
    IDiscoveryCurationSubmitService discoveryCurationSubmitService,
    IDiscoverySubmissionHoldService discoverySubmissionHoldService,
    IOptions<SubmitStagingOptions> submitStagingOptions,
    ILogger<PostDiscoveryCurationHandler> logger) : IPostDiscoveryCurationHandler
{
    public async Task<HttpResponseData> HandleFromMcpSignIn(
        IHandlerContext ctx,
        Api.Models.DiscoverySubmitRequest model,
        CancellationToken c)
    {
        if (model.DiscoveryResultsDocumentIds is { Length: > DiscoveryMcpSubmitRules.MaxReports })
        {
            return await ctx.BadRequest(new DiscoveryErrorResponse
            {
                Message = $"A submit from an MCP sign-in can carry at most {DiscoveryMcpSubmitRules.MaxReports} " +
                          "reports. Send fewer ids and submit the rest separately."
            }, c);
        }

        return await Handle(ctx, model, c);
    }

    public async Task<HttpResponseData> Handle(
        IHandlerContext ctx,
        Api.Models.DiscoverySubmitRequest model,
        CancellationToken c)
    {
        if (ctx.HasScope(DiscoveryPermissions.CurateSupervised))
        {
            // With submitStaging on, a supervised submit goes straight to staging (#2253).
            return submitStagingOptions.Value.Enabled
                ? await Stage(ctx, model, c)
                : await Hold(ctx, model, c);
        }

        if (DiscoverySubmitterNotesRules.Present(model))
        {
            // #2215: notes and retry keys are kept only on a held submission, so an applied submit is refused
            // rather than applied with them dropped. It also keeps the MCP submit to supervised accounts (#2213).
            return await ctx.Json(HttpStatusCode.Forbidden, new DiscoveryErrorResponse
            {
                Message = "submissionNote, submitterItems and idempotencyKey need a supervised account."
            }, c);
        }

        // With submitStaging on, the staged documents are attributed to the curating caller (S9, #1686).
        model.StagingSubmitter = string.IsNullOrWhiteSpace(ctx.Subject)
            ? null
            : new StagedSubmissionSubmitter
            {
                Subject = ctx.Subject,
                DisplayName = ctx.CuratorDisplayName(),
                Permission = DiscoveryPermissions.Curate
            };

        return await Answer(ctx, await discoveryCurationSubmitService.SubmitAsync(model, c), c);
    }

    private async Task<HttpResponseData> Stage(
        IHandlerContext ctx,
        Api.Models.DiscoverySubmitRequest model,
        CancellationToken c)
    {
        if (string.IsNullOrWhiteSpace(ctx.Subject))
        {
            logger.LogError("Supervised discovery submit has no subject claim.");
            return await ctx.BadRequest(new DiscoveryErrorResponse { Message = "Missing subject." }, c);
        }

        var supervisors = ctx.ClaimValues(DiscoveryPermissions.SupervisorsClaim);
        model.StagingSubmitter = new StagedSubmissionSubmitter
        {
            Subject = ctx.Subject,
            DisplayName = ctx.CuratorDisplayName(),
            Permission = DiscoveryPermissions.CurateSupervised,
            Supervised = true,
            SupervisorSubjects = supervisors.Count > 0 ? supervisors.ToArray() : null
        };

        return await Answer(ctx, await discoveryCurationSubmitService.StageSupervisedAsync(model, c), c);
    }

    private async Task<HttpResponseData> Answer(
        IHandlerContext ctx,
        DiscoveryCurationSubmitResult result,
        CancellationToken c)
    {
        return result.Status switch
        {
            DiscoveryCurationSubmitStatus.InvalidRequest when result.UnknownResultIds is { } ids =>
                await ctx.BadRequest(new DiscoveryUnknownResultIdsResponse
                {
                    Message = result.Message!,
                    ResultIds = ids.ToArray()
                }, c),
            DiscoveryCurationSubmitStatus.InvalidRequest =>
                await ctx.BadRequest(new DiscoveryErrorResponse { Message = result.Message! }, c),
            DiscoveryCurationSubmitStatus.Ok =>
                await ctx.Ok(result.Outcome!.ToDto(), c),
            DiscoveryCurationSubmitStatus.LanguageDecisionRequired =>
                await ctx.Ok(result.Outcome!.ToDto(), c),
            DiscoveryCurationSubmitStatus.KindDecisionRequired =>
                await ctx.Ok(result.Outcome!.ToDto(), c),
            DiscoveryCurationSubmitStatus.InvalidKindDecision =>
                await ctx.BadRequest(result.Outcome!.ToDto(), c),
            DiscoveryCurationSubmitStatus.KindTargetConflict =>
                await ctx.Conflict(result.Outcome!.ToDto(), c),
            DiscoveryCurationSubmitStatus.IdentityDecisionRequired =>
                await ctx.Ok(result.Outcome!.ToDto(), c),
            DiscoveryCurationSubmitStatus.Conflict =>
                await ctx.Conflict(new DiscoveryUnavailableReportsResponse
                {
                    Message = "One or more reports are not available for curation.",
                    DocumentIds = (result.UnavailableDocumentIds ?? []).ToArray()
                }, c),
            DiscoveryCurationSubmitStatus.Failed =>
                await ctx.InternalError(new DiscoveryErrorResponse { Message = "Failure" }, c),
            _ => await LogAndFail(ctx, c)
        };
    }

    private async Task<HttpResponseData> Hold(
        IHandlerContext ctx,
        Api.Models.DiscoverySubmitRequest model,
        CancellationToken c)
    {
        if (string.IsNullOrWhiteSpace(ctx.Subject))
        {
            logger.LogError("Supervised discovery submit has no subject claim.");
            return await ctx.BadRequest(new DiscoveryErrorResponse { Message = "Missing subject." }, c);
        }

        model.SubmitterDisplayName = ctx.CuratorDisplayName();
        var held = await discoverySubmissionHoldService.HoldAsync(model, ctx.Subject,
            ctx.ClaimValues(DiscoveryPermissions.SupervisorsClaim), c);
        return held.Status switch
        {
            DiscoverySubmissionHoldStatus.Held => await ctx.Accepted(
                new DiscoverySubmissionHeldResponse
                {
                    SubmissionId = held.SubmissionId!.Value,
                    Status = "Pending"
                }, c),
            DiscoverySubmissionHoldStatus.Conflict => await ctx.Conflict(
                new DiscoveryUnavailableReportsResponse
                {
                    Message = "One or more reports are not available for curation.",
                    DocumentIds = (held.UnavailableDocumentIds ?? []).ToArray(),
                    SubmissionIds = held.ExistingSubmissionIds is { Count: > 0 } existing ? existing.ToArray() : null
                }, c),
            DiscoverySubmissionHoldStatus.IdempotencyKeyReused => await ctx.Conflict(
                new DiscoveryUnavailableReportsResponse
                {
                    Message = "The idempotencyKey was already used for a different set of reports.",
                    SubmissionIds = held.ExistingSubmissionIds?.ToArray()
                }, c),
            DiscoverySubmissionHoldStatus.InvalidResultIds => await ctx.BadRequest(
                new DiscoveryUnknownResultIdsResponse
                {
                    Message = "Result ids are not in the submitted reports.",
                    ResultIds = (held.UnknownResultIds ?? []).ToArray()
                }, c),
            DiscoverySubmissionHoldStatus.InvalidSubjectSuggestions => await ctx.BadRequest(
                new DiscoveryErrorResponse
                {
                    Message = "Invalid subject suggestions: " + string.Join(" ", held.SubjectSuggestionErrors ?? [])
                }, c),
            DiscoverySubmissionHoldStatus.InvalidSubmitterNotes => await ctx.BadRequest(
                new DiscoveryErrorResponse
                {
                    Message = "Invalid submitter notes: " + string.Join(" ", held.SubmitterNoteErrors ?? [])
                }, c),
            _ => await ctx.InternalError(new DiscoveryErrorResponse { Message = "Failure" }, c)
        };
    }

    private async Task<HttpResponseData> LogAndFail(IHandlerContext ctx, CancellationToken c)
    {
        logger.LogError("Discovery curation submit failed with unexpected status.");
        return await ctx.InternalError(new DiscoveryErrorResponse { Message = "Failure" }, c);
    }
}
