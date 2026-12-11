using System.Net;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Azure.Functions.Worker.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Api.Configuration;
using Api.Dtos;
using Api.Factories;
using Api.Handlers;
using Azure.Diagnostics;
using RedditPodcastPoster.Models.StagedSubmissions;
using RedditPodcastPoster.UrlSubmission.Staging;

namespace Api.Controllers;

/// <summary>
/// Read slice of staged submits (#1685 / S8): GET one item and list items. Behind <c>submitStaging:Enabled</c>; with
/// the flag off both routes answer 404. Provisional rules until the S8 proposal is shared:
/// a curator (<c>curate</c> or <c>curate:supervised</c>) reads any item, and <c>mine=true</c> narrows the list to their
/// own; a submitter (<c>submit</c> only) reads only their own items, and their list is always their own.
/// Another subject's item is answered as 404, so its existence is not revealed.
/// </summary>
public class StagedSubmissionsController(
    IStagedSubmissionService stagedSubmissionService,
    IOptions<SubmitStagingOptions> submitStagingOptions,
    IClientPrincipalFactory clientPrincipalFactory,
    ILogger<StagedSubmissionsController> logger,
    IOptions<HostingOptions> hostingOptions,
    IMemoryProbeOrchestrator memoryProbeOrchestrator)
    : MemoryProbedHttpBaseClass(clientPrincipalFactory, hostingOptions, memoryProbeOrchestrator, logger)
{
    private const string CuratorScope = "curate";
    private const string SupervisedCuratorScope = "curate:supervised";
    private const string SubmitterScope = "submit";

    private static readonly string[] AllowedScopes = [CuratorScope, SupervisedCuratorScope, SubmitterScope];

    [Function("StagedSubmissionGet")]
    public async Task<HttpResponseData> GetById(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "StagedSubmissions/{stagedSubmissionId:guid}")]
        HttpRequestData req,
        Guid stagedSubmissionId,
        FunctionContext _,
        CancellationToken ct
    )
    {
        // The flag is checked before auth, so with submitStaging off every caller gets the same 404.
        if (!submitStagingOptions.Value.Enabled)
        {
            return req.CreateResponse(HttpStatusCode.NotFound);
        }

        return await HandleRequest(
            req,
            AllowedScopes,
            (ctx, c) => HandleGet(ctx, stagedSubmissionId, c),
            Unauthorised,
            ct);
    }

    [Function("StagedSubmissionList")]
    public async Task<HttpResponseData> List(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "StagedSubmissions")]
        HttpRequestData req,
        FunctionContext _,
        CancellationToken ct
    )
    {
        // The flag is checked before auth, so with submitStaging off every caller gets the same 404.
        if (!submitStagingOptions.Value.Enabled)
        {
            return req.CreateResponse(HttpStatusCode.NotFound);
        }

        return await HandleRequest(
            req,
            AllowedScopes,
            HandleList,
            Unauthorised,
            ct);
    }

    private async Task<HttpResponseData> HandleGet(IHandlerContext ctx, Guid stagedSubmissionId, CancellationToken ct)
    {
        var submission = await stagedSubmissionService.Get(stagedSubmissionId, ct);
        if (submission is null || !CanRead(ctx, submission))
        {
            return ctx.NotFound();
        }

        return await ctx.Ok(StagedSubmissionDto.From(submission), ct);
    }

    private async Task<HttpResponseData> HandleList(IHandlerContext ctx, CancellationToken ct)
    {
        StagedSubmissionState? state = null;
        var stateQuery = ctx.Query("state");
        if (!string.IsNullOrWhiteSpace(stateQuery))
        {
            if (!Enum.TryParse<StagedSubmissionState>(stateQuery, ignoreCase: true, out var parsed)
                || !Enum.IsDefined(parsed))
            {
                return await ctx.BadRequest(new { Message = "Unknown staged submission state." }, ct);
            }

            state = parsed;
        }

        var mine = IsTrue(ctx.Query("mine"));
        var curator = IsCurator(ctx);

        string? subjectFilter = null;
        if (!curator || mine)
        {
            if (string.IsNullOrWhiteSpace(ctx.Subject))
            {
                return await Unauthorised(ctx, ct);
            }

            subjectFilter = ctx.Subject;
        }

        var items = await stagedSubmissionService.List(state, subjectFilter, ct);
        return await ctx.Ok(items.Select(StagedSubmissionDto.From).ToArray(), ct);
    }

    private static bool CanRead(IHandlerContext ctx, StagedSubmission submission) =>
        IsCurator(ctx)
        || (!string.IsNullOrEmpty(ctx.Subject)
            && string.Equals(submission.Submitter.Subject, ctx.Subject, StringComparison.Ordinal));

    private static bool IsCurator(IHandlerContext ctx) =>
        ctx.HasScope(CuratorScope) || ctx.HasScope(SupervisedCuratorScope);

    private static bool IsTrue(string? value) =>
        string.Equals(value, "true", StringComparison.OrdinalIgnoreCase) || value == "1";
}
