using Api.Middleware;
using Api.Models;
using System.Net;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Azure.Functions.Worker.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Api.Configuration;
using Api.Dtos;
using Api.Factories;
using Api.Handlers;
using Api.Services.Discovery;
using Api.Services;
using Azure.Diagnostics;
using RedditPodcastPoster.Models.ContentKinds;
using RedditPodcastPoster.Models.StagedSubmissions;
using RedditPodcastPoster.Configuration.Options;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;
using RedditPodcastPoster.PodcastServices.Abstractions.Models;
using RedditPodcastPoster.UrlSubmission.Categorisation;
using RedditPodcastPoster.UrlSubmission.Languages;
using RedditPodcastPoster.UrlSubmission.Models;
using RedditPodcastPoster.UrlSubmission.Staging;

namespace Api.Controllers;

/// <summary>
/// Staged submits (#1685 / S8, proposal §4.2): GET one item and list items (#1725), POST commit and POST discard.
/// The read routes (GET, list) and the supervisor routes are behind <c>submitStaging:Enabled</c>; with the flag off each
/// answers 404 before any auth check. Commit and discard do not depend on the flag (#1844), so pending items stay
/// committable and discardable when it is off. A supervised Add is rejected with the flag off (committer <c>Disabled</c>, 404, #1849).
/// Provisional rules until the proposal's open points are settled: another subject's item is 404 for a submitter
/// (never 403); a curator's list defaults to every item (mine off), and a submitter's list is always their own.
/// Curators (<c>curate</c>, <c>curate:supervised</c>) and supervisors (<c>supervise</c>) read any item. A supervised curator's commit (curate:supervised, with or without curate) moves their own item to
/// AwaitingSupervisorReview rather than committing it.
/// </summary>
public class StagedSubmissionsController(
    IStagedSubmissionService stagedSubmissionService,
    IStagedSubmissionCommitter stagedSubmissionCommitter,
    IStagedSubmissionBulkCommitter stagedSubmissionBulkCommitter,
    IOptions<SubmitStagingOptions> submitStagingOptions,
    IOptions<IndexerOptions> indexerOptions,
    IClientPrincipalFactory clientPrincipalFactory,
    ILogger<StagedSubmissionsController> logger,
    IOptions<HostingOptions> hostingOptions,
    IMemoryProbeOrchestrator memoryProbeOrchestrator,
    ILookupRepository lookupRepository,
    IStagedSubmissionChoicesService stagedSubmissionChoicesService,
    IStagedDiscoveryCardReader stagedDiscoveryCardReader)
    : MemoryProbedHttpBaseClass(clientPrincipalFactory, hostingOptions, memoryProbeOrchestrator, logger)
{
    private const string CuratorScope = "curate";
    private const string SupervisedCuratorScope = "curate:supervised";
    private const string SubmitterScope = "submit";

    private const string SuperviseScope = "supervise";

    private static readonly string[] ReadScopes = [CuratorScope, SupervisedCuratorScope, SubmitterScope, SuperviseScope];
    private static readonly string[] SupervisorScopes = [SuperviseScope, "admin"];
    private static readonly string[] CommitScopes = [CuratorScope, SupervisedCuratorScope];
    private static readonly string[] DiscardScopes = [CuratorScope, SupervisedCuratorScope, SubmitterScope];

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
            ReadScopes,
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
            ReadScopes,
            HandleList,
            Unauthorised,
            ct);
    }

    [Function("StagedSubmissionCommit")]
    public async Task<HttpResponseData> Commit(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "StagedSubmissions/{stagedSubmissionId:guid}/commit")]
        HttpRequestData req,
        Guid stagedSubmissionId,
        [FromBody] StagedSubmissionCommitRequest? body,
        FunctionContext _,
        CancellationToken ct
    )
    {
        // Commit does not depend on submitStaging (#1844): a pending item stays committable with the flag off.
        var ifMatch = req.Headers.TryGetValues("If-Match", out var values) ? values.FirstOrDefault() : null;
        return await HandleRequest(
            req,
            CommitScopes,
            body,
            (ctx, model, c) => HandleCommit(ctx, stagedSubmissionId, ifMatch, model, c),
            Unauthorised,
            ct);
    }

    /// <summary>
    /// Replaces the curator's choices for the episode on a staged item (#2253): a command that answers 202; read the
    /// item again to see them. Like commit, it does not depend on submitStaging.
    /// </summary>
    [Function("StagedSubmissionSetChoices")]
    public async Task<HttpResponseData> SetChoices(
        [HttpTrigger(AuthorizationLevel.Anonymous, "put", Route = "StagedSubmissions/{stagedSubmissionId:guid}/choices")]
        HttpRequestData req,
        Guid stagedSubmissionId,
        [FromBody] StagedSubmissionChoicesDto? body,
        FunctionContext _,
        CancellationToken ct
    )
    {
        var ifMatch = req.Headers.TryGetValues("If-Match", out var values) ? values.FirstOrDefault() : null;
        return await HandleRequest(
            req,
            CommitScopes,
            body,
            (ctx, model, c) => HandleSetChoices(ctx, stagedSubmissionId, ifMatch, model, c),
            Unauthorised,
            ct);
    }

    /// <summary>
    /// Stages one URL from the signed-out queue (#2019, Api#353). Any holder of <c>curate</c>, supervised curators
    /// included, because it only creates a pending item. Never an immediate submit; 404 with the flag off.
    /// </summary>
    [Function("StagedSubmissionPromote")]
    public async Task<HttpResponseData> Promote(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "StagedSubmissions/promote")]
        HttpRequestData req,
        [FromBody] StagedSubmissionPromoteRequest? body,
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
            [CuratorScope],
            body,
            HandlePromote,
            Unauthorised,
            ct);
    }

    /// <summary>
    /// What a signed-out queue URL is and what promoting it would do (#2172). The same access as promote; a query
    /// that writes nothing.
    /// </summary>
    [Function("StagedSubmissionPromotePreview")]
    public async Task<HttpResponseData> PromotePreview(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "StagedSubmissions/promote/preview")]
        HttpRequestData req,
        [FromBody] StagedSubmissionPromoteRequest? body,
        FunctionContext _,
        CancellationToken ct
    )
    {
        // The flag is checked before auth, as for promote.
        if (!submitStagingOptions.Value.Enabled)
        {
            return req.CreateResponse(HttpStatusCode.NotFound);
        }

        return await HandleRequest(
            req,
            [CuratorScope],
            body,
            HandlePromotePreview,
            Unauthorised,
            ct);
    }

    /// <summary>
    /// "Add all high-confidence" (S9, #1686): commits every staged Discovery item with a High-confidence guess and a
    /// settled kind and parent. Full curators only (<c>curate</c>); a supervised curator's Adds still go to review.
    /// Answers with each item's outcome; one failure never undoes the others.
    /// </summary>
    [Function("StagedSubmissionCommitHighConfidence")]
    public async Task<HttpResponseData> CommitHighConfidence(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "StagedSubmissions/commit-high-confidence")]
        HttpRequestData req,
        FunctionContext _,
        CancellationToken ct
    )
    {
        if (!submitStagingOptions.Value.Enabled)
        {
            return req.CreateResponse(HttpStatusCode.NotFound);
        }

        return await HandleRequest(
            req,
            [CuratorScope],
            async (ctx, c) =>
            {
                if (string.IsNullOrWhiteSpace(ctx.Subject))
                {
                    return await Unauthorised(ctx, c);
                }

                if (ctx.HasScope(SupervisedCuratorScope))
                {
                    return await ctx.Json(HttpStatusCode.Forbidden,
                        new { Message = "A supervised curator cannot commit: send your own items to supervisor review." }, c);
                }

                var items = await stagedSubmissionBulkCommitter.CommitHighConfidence(
                    ctx.Subject, CuratorIndexingContext.Create(indexerOptions.Value), c);
                logger.LogInformation(
                    "Bulk staged commit: {Committed} committed, {Refused} attempted but not committed, {Skipped} left staged.",
                    items.Count(x => x.Succeeded), items.Count(x => x.Attempted && !x.Succeeded),
                    items.Count(x => !x.Attempted));
                return await ctx.Json(HttpStatusCode.OK, items.Select(x => new
                {
                    StagedSubmissionId = x.StagedSubmissionId,
                    Outcome = x.Outcome?.Outcome.ToString(),
                    Committed = x.Succeeded,
                    Skipped = !x.Attempted,
                    Reason = x.SkippedReason ?? x.Outcome?.Message
                }).ToArray(), c);
            },
            Unauthorised,
            ct);
    }

    /// <summary>
    /// A supervisor approves an item a supervised curator Added (it is AwaitingSupervisorReview): runs the normal commit
    /// with the stored decision (S8, #1685). Route and scopes (supervise or admin, never curate:supervised). Needs <c>If-Match</c>; answers a command outcome.
    /// </summary>
    [Function("StagedSubmissionApprove")]
    public async Task<HttpResponseData> Approve(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "StagedSubmissions/{stagedSubmissionId:guid}/approve")]
        HttpRequestData req,
        Guid stagedSubmissionId,
        FunctionContext _,
        CancellationToken ct
    )
    {
        if (!submitStagingOptions.Value.Enabled)
        {
            return req.CreateResponse(HttpStatusCode.NotFound);
        }

        var ifMatch = req.Headers.TryGetValues("If-Match", out var values) ? values.FirstOrDefault() : null;
        return await HandleRequest(
            req,
            SupervisorScopes,
            async (ctx, c) =>
            {
                if (!IsSupervisor(ctx) || string.IsNullOrWhiteSpace(ctx.Subject))
                {
                    return await Unauthorised(ctx, c);
                }

                if (string.IsNullOrWhiteSpace(ifMatch))
                {
                    return await ctx.Json(HttpStatusCode.PreconditionRequired,
                        new { Message = "If-Match with the item's ETag is required." }, c);
                }

                var outcome = await stagedSubmissionCommitter.ApproveSupervisorReview(
                    stagedSubmissionId, ifMatch, ctx.Subject, IsAdmin(ctx), CuratorIndexingContext.Create(indexerOptions.Value), c);
                logger.LogInformation("Staged approve {StagedSubmissionId} outcome {Outcome}.",
                    stagedSubmissionId, outcome.Outcome);
                return await WriteCommitOutcome(ctx, outcome, c);
            },
            Unauthorised,
            ct);
    }

    /// <summary>
    /// Supervisor bulk approve (#1802, slice B of #1686): approves the named items awaiting supervisor review, each through
    /// the single-item approve with its own ETag. Same scopes as <c>approve</c> (supervise or admin, never curate:supervised).
    /// At most <see cref="StagedSubmissionBulkCommitter.MaxPerCall"/> distinct items. Answers 200 with one outcome per item
    /// (a command outcome, never the documents); one failing item never undoes the others.
    /// </summary>
    [Function("StagedSubmissionBulkApprove")]
    public async Task<HttpResponseData> BulkApprove(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "StagedSubmissions/bulk-approve")]
        HttpRequestData req,
        [FromBody] StagedSubmissionBulkApproveRequest? body,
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
            SupervisorScopes,
            body,
            async (ctx, model, c) =>
            {
                if (!IsSupervisor(ctx) || string.IsNullOrWhiteSpace(ctx.Subject))
                {
                    return await Unauthorised(ctx, model, c);
                }

                if (model?.Items is not { Length: > 0 } || model.Items.Any(x => x is null))
                {
                    return await ctx.BadRequest(new { Message = "A bulk approve needs a non-empty list of items." }, c);
                }

                if (model.Items.Select(x => x.Id).Distinct().Count() > StagedSubmissionBulkCommitter.MaxPerCall)
                {
                    return await ctx.BadRequest(
                        new { Message = $"At most {StagedSubmissionBulkCommitter.MaxPerCall} distinct items may be approved in one call." }, c);
                }

                var results = await stagedSubmissionBulkCommitter.ApproveSupervisorReviews(
                    ctx.Subject,
                    IsAdmin(ctx),
                    model.Items.Select(x => new StagedBulkApproveRequestItem(x.Id, x.ETag)).ToArray(),
                    CuratorIndexingContext.Create(indexerOptions.Value),
                    c);
                var committed = results.Count(x => x.Succeeded);
                var notAttempted = results.Count(x => x.Outcome.Outcome == StagedCommitOutcomeKind.NotAttempted);
                logger.LogInformation(
                    "Bulk staged approve: {Committed} committed, {NotCommitted} not committed, {NotAttempted} not attempted.",
                    committed, results.Count - committed - notAttempted, notAttempted);
                return await ctx.Json(HttpStatusCode.OK, new StagedSubmissionBulkApproveResponse
                {
                    Items = results.Select(x => new StagedSubmissionBulkApproveItemDto
                    {
                        Id = x.StagedSubmissionId,
                        Committed = x.Succeeded,
                        Result = ToCommitOutcomeDto(x.Outcome)
                    }).ToArray(),
                    Committed = committed,
                    NotCommitted = results.Count - committed - notAttempted,
                    NotAttempted = notAttempted
                }, c);
            },
            Unauthorised,
            ct);
    }

    /// <summary>
    /// A supervisor sends an AwaitingSupervisorReview item back to Staged with a reason, clearing the stored decision
    /// (S8, #1685). Route and scopes as for approve. Needs <c>If-Match</c> and a non-blank reason.
    /// </summary>
    [Function("StagedSubmissionReturn")]
    public async Task<HttpResponseData> Return(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "StagedSubmissions/{stagedSubmissionId:guid}/return")]
        HttpRequestData req,
        Guid stagedSubmissionId,
        [FromBody] StagedSubmissionDiscardRequest? body,
        FunctionContext _,
        CancellationToken ct
    )
    {
        if (!submitStagingOptions.Value.Enabled)
        {
            return req.CreateResponse(HttpStatusCode.NotFound);
        }

        var ifMatch = req.Headers.TryGetValues("If-Match", out var values) ? values.FirstOrDefault() : null;
        return await HandleRequest(
            req,
            SupervisorScopes,
            body,
            async (ctx, model, c) =>
            {
                if (!IsSupervisor(ctx) || string.IsNullOrWhiteSpace(ctx.Subject))
                {
                    return await Unauthorised(ctx, model, c);
                }

                if (string.IsNullOrWhiteSpace(ifMatch))
                {
                    return await ctx.Json(HttpStatusCode.PreconditionRequired,
                        new { Message = "If-Match with the item's ETag is required." }, c);
                }

                if (string.IsNullOrWhiteSpace(model?.Reason))
                {
                    return await ctx.BadRequest(new { Message = "A return needs a non-blank reason." }, c);
                }

                var outcome = await stagedSubmissionCommitter.ReturnSupervisorReview(
                    stagedSubmissionId, ifMatch, ctx.Subject, IsAdmin(ctx), model.Reason, c);
                logger.LogInformation("Staged return {StagedSubmissionId} outcome {Outcome}.",
                    stagedSubmissionId, outcome.Outcome);
                return await WriteCommitOutcome(ctx, outcome, c);
            },
            Unauthorised,
            ct);
    }

    [Function("StagedSubmissionDiscard")]
    public async Task<HttpResponseData> Discard(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "StagedSubmissions/{stagedSubmissionId:guid}/discard")]
        HttpRequestData req,
        Guid stagedSubmissionId,
        FunctionContext _,
        CancellationToken ct
    )
    {
        // Discard does not depend on submitStaging (#1844): a pending item stays discardable with the flag off.
        return await HandleRequest(
            req,
            DiscardScopes,
            async (ctx, c) =>
            {
                // The body is optional (#2332), so it is read here, after the caller has been authorised.
                var body = await StagedSubmissionDiscardRequestReader.ReadAsync(req.Body, c);
                return body.IsValid
                    ? await HandleDiscard(ctx, stagedSubmissionId, body.Reason, c)
                    : await ctx.BadRequest(ApiErrorResponse.Failure(FunctionInputBindingFailure.DefaultMessage), c);
            },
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

        var cards = await stagedDiscoveryCardReader.Read([submission], ct);
        var response = await ctx.Ok(StagedSubmissionDto.From(submission,
            includeSubmittedBy: SeesSubmittedBy(ctx), discovery: cards.GetValueOrDefault(submission.Id)), ct);
        if (!string.IsNullOrWhiteSpace(submission.ETag))
        {
            // Same value as the body's etag (#1817): what approve, return and commit validate as If-Match.
            response.Headers.Remove("ETag");
            response.Headers.Add("ETag", submission.ETag);
        }

        return response;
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
        var readsAny = CanReadAny(ctx);

        string? subjectFilter = null;
        if (!readsAny || mine)
        {
            if (string.IsNullOrWhiteSpace(ctx.Subject))
            {
                return await Unauthorised(ctx, ct);
            }

            subjectFilter = ctx.Subject;
        }

        var items = await stagedSubmissionService.List(state, subjectFilter, ct);
        var cards = await stagedDiscoveryCardReader.Read(items, ct);
        return await ctx.Ok(items.Select(i => StagedSubmissionDto.From(i, includeScrapedDescription: false,
            includeSubmittedBy: SeesSubmittedBy(ctx), discovery: cards.GetValueOrDefault(i.Id))).ToArray(), ct);
    }

    private async Task<HttpResponseData> HandlePromote(
        IHandlerContext ctx,
        StagedSubmissionPromoteRequest? body,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(ctx.Subject))
        {
            return await ctx.BadRequest(new { Message = "A promote needs the caller's subject." }, ct);
        }

        if (!TryReadPromoteUrl(body, out var url))
        {
            return await ctx.BadRequest(new { Message = "A promote needs an absolute http or https url." }, ct);
        }

        var (submitter, submitOptions, indexingContext) = await PromoteInputs(ctx);

        StageOutcome outcome;
        try
        {
            outcome = await stagedSubmissionService.StagePromoted(url, submitter, indexingContext, submitOptions, ct);
        }
        catch (Exception ex) when (ex is AmbiguousPodcastNameException or AmbiguousParentNameException)
        {
            logger.LogWarning(ex, "Staged promote of '{Url}' matches more than one parent by name.", url);
            outcome = StageOutcome.Rejected(
                "More than one parent has this link's name. Submit it as a curator and choose one.");
        }

        logger.LogInformation("Staged promote of '{Url}' outcome {Outcome}.", url, outcome.Kind);
        var (status, name) = outcome.Kind switch
        {
            StageOutcomeKind.Staged => (HttpStatusCode.OK, "Staged"),
            StageOutcomeKind.AlreadyStaged or StageOutcomeKind.StagedByOther => (HttpStatusCode.OK, "AlreadyStaged"),
            StageOutcomeKind.AlreadyInCatalogue => (HttpStatusCode.OK, "AlreadyInCatalogue"),
            StageOutcomeKind.Rejected => (HttpStatusCode.UnprocessableEntity, "Rejected"),
            StageOutcomeKind.Busy => (HttpStatusCode.Conflict, "InProgress"),
            // Immediate cannot come from a promote; Disabled is answered before auth.
            _ => throw new InvalidOperationException($"Unexpected promote outcome '{outcome.Kind}'.")
        };

        return await ctx.Json(status, new StagedSubmissionPromoteOutcomeDto
        {
            Outcome = name,
            Staged = outcome.StagedSubmissionId is { } id
                ? new SubmitUrlStagedBody(
                    id,
                    (outcome.Guess?.Kind ?? ContentKind.Episode).ToString(),
                    (outcome.Guess?.Confidence ?? StagedSubmissionConfidence.Low).ToString())
                : null,
            Message = outcome.RejectionMessage
        }, ct);
    }

    private static bool TryReadPromoteUrl(StagedSubmissionPromoteRequest? body, out Uri url) =>
        Uri.TryCreate(body?.Url, UriKind.Absolute, out url!)
        && (url.Scheme == Uri.UriSchemeHttp || url.Scheme == Uri.UriSchemeHttps);

    /// <summary>The submitter and options a promote and its preview share, so the two cannot disagree.</summary>
    private async Task<(StagedSubmissionSubmitter, SubmitOptions, IndexingContext)> PromoteInputs(IHandlerContext ctx)
    {
        // A supervised curator also holds curate. Their item is recorded as supervised, as a supervised discovery
        // submit's is, so no direct commit (theirs or anyone's) can take it: only a supervisor's approval commits it.
        var supervised = ctx.HasScope(SupervisedCuratorScope);
        var submitter = new StagedSubmissionSubmitter
        {
            Subject = ctx.Subject!,
            DisplayName = ctx.CuratorDisplayName(),
            Permission = supervised ? SupervisedCuratorScope : CuratorScope,
            Supervised = supervised
        };
        // The options of a header-on website submit (SubmitUrlService): language and identity answers come at commit.
        var submitOptions = new SubmitOptions(
            null,
            true,
            EnforceLanguageGate: true,
            SupportedLanguageCodes: await SupportedLanguageCodeSource.Load(lookupRepository));
        var indexingContext = new IndexingContext
        {
            SkipPodcastDiscovery = false,
            SkipExpensiveYouTubeQueries = false,
            SkipExpensiveSpotifyQueries = false
        };

        return (submitter, submitOptions, indexingContext);
    }

    private async Task<HttpResponseData> HandlePromotePreview(
        IHandlerContext ctx,
        StagedSubmissionPromoteRequest? body,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(ctx.Subject))
        {
            return await ctx.BadRequest(new { Message = "A promote preview needs the caller's subject." }, ct);
        }

        if (!TryReadPromoteUrl(body, out var url))
        {
            return await ctx.BadRequest(new { Message = "A promote preview needs an absolute http or https url." }, ct);
        }

        var (submitter, submitOptions, indexingContext) = await PromoteInputs(ctx);
        var preview = await stagedSubmissionService.PreviewPromoted(url, submitter, indexingContext, submitOptions, ct);
        if (preview.Failure != null)
        {
            logger.LogWarning(preview.Failure, "Promote preview of '{Url}' could not read everything.", url);
        }

        return await ctx.Ok(new StagedSubmissionPromotePreviewResponse
        {
            Outcome = preview.Outcome.ToString(),
            Readable = preview.Readable,
            Title = preview.Title,
            Publisher = preview.Publisher,
            Thumbnail = preview.Thumbnail,
            ContentKind = Enum.TryParse<ContentKindDto>(preview.ContentKind, out var contentKind) ? contentKind : null,
            Existing = preview.Existing is { } existing
                ? new StagedSubmissionPromotePreviewItem
                {
                    Id = existing.Id, Title = existing.Title, ParentName = existing.ParentName
                }
                : null,
            SubmitWouldAddLink = preview.SubmitWouldAddLink,
            Parent = preview.Parent is { } parent
                ? new StagedSubmissionPromotePreviewParent
                {
                    Mode = parent.Mode.ToString(), Kind = parent.Kind.ToString(), Id = parent.Id, Name = parent.Name
                }
                : null,
            StagedSubmissionId = preview.StagedSubmissionId,
            NeedsAnswers = preview.NeedsAnswers?.ToArray() ?? [],
            Message = preview.Message
        }, ct);
    }

    private async Task<HttpResponseData> HandleCommit(
        IHandlerContext ctx,
        Guid stagedSubmissionId,
        string? ifMatch,
        StagedSubmissionCommitRequest? body,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(ctx.Subject))
        {
            return await Unauthorised(ctx, body, ct);
        }

        if (string.IsNullOrWhiteSpace(ifMatch))
        {
            return await ctx.Json(HttpStatusCode.PreconditionRequired,
                new { Message = "If-Match with the item's ETag is required." }, ct);
        }

        if (!TryBuildDecision(body, out var decision, out var error))
        {
            // The same outcome shape the committer answers with (a superset of the old { message } body).
            return await ctx.Json(HttpStatusCode.BadRequest,
                ToCommitOutcomeDto(StagedCommitOutcome.Of(StagedCommitOutcomeKind.InvalidDecision, error)), ct);
        }

        var indexingContext = CuratorIndexingContext.Create(indexerOptions.Value);
        // Only a full curator (curate) commits directly; a supervised-only curator's Add goes to supervisor review.
        // A supervised curator also holds curate, so curate:supervised decides: their Add only goes to review (#2021).
        var outcome = ctx.HasScope(CuratorScope) && !ctx.HasScope(SupervisedCuratorScope)
            ? IsSupervisor(ctx)
                ? await stagedSubmissionCommitter.CommitAsSupervisor(
                    stagedSubmissionId, ifMatch, decision, ctx.Subject, IsAdmin(ctx), indexingContext, ct)
                : await stagedSubmissionCommitter.Commit(
                    stagedSubmissionId, ifMatch, decision, ctx.Subject, indexingContext, ct)
            : await stagedSubmissionCommitter.SubmitForSupervisorReview(
                stagedSubmissionId, ifMatch, ctx.Subject, decision,
                ctx.ClaimValues(DiscoveryPermissions.SupervisorsClaim), ct);

        logger.LogInformation("Staged commit {StagedSubmissionId} outcome {Outcome}.",
            stagedSubmissionId, outcome.Outcome);

        return await WriteCommitOutcome(ctx, outcome, ct);
    }

    private async Task<HttpResponseData> HandleSetChoices(
        IHandlerContext ctx,
        Guid stagedSubmissionId,
        string? ifMatch,
        StagedSubmissionChoicesDto? body,
        CancellationToken ct)
    {
        if (string.IsNullOrEmpty(ctx.Subject))
        {
            return ctx.NotFound();
        }

        if (string.IsNullOrWhiteSpace(ifMatch))
        {
            return await ctx.Json(HttpStatusCode.PreconditionRequired,
                new { Message = "If-Match with the item's ETag is required." }, ct);
        }

        if (body is null)
        {
            return await ctx.BadRequest(new { Message = "A choices body is required." }, ct);
        }

        var actor = new StagedSubmissionActor(
            ctx.Subject, ctx.HasScope(CuratorScope) && !ctx.HasScope(SupervisedCuratorScope), IsSupervisor(ctx),
            IsAdmin(ctx));
        var result = await stagedSubmissionChoicesService.Set(
            stagedSubmissionId, ifMatch, body.ToModel(), actor, ct);
        return result.Outcome switch
        {
            SetChoicesOutcome.Saved => ctx.Accepted(),
            SetChoicesOutcome.NotFound => ctx.NotFound(),
            SetChoicesOutcome.NotPermitted => await ctx.Json(HttpStatusCode.Forbidden,
                new { Message = "Choices are set by whoever may create this item." }, ct),
            SetChoicesOutcome.NotEditable => await ctx.Conflict(
                new { Message = "The staged submission is being committed, or is already committed or discarded." }, ct),
            SetChoicesOutcome.Invalid => await ctx.BadRequest(new { result.Message }, ct),
            SetChoicesOutcome.Conflict => await ctx.Json(HttpStatusCode.PreconditionFailed,
                new { Message = "The item changed; read it again." }, ct),
            _ => ctx.InternalError()
        };
    }

    private async Task<HttpResponseData> HandleDiscard(
        IHandlerContext ctx,
        Guid stagedSubmissionId,
        string? reason,
        CancellationToken ct)
    {
        // The service authorises the actor: a submitter discards only their own item, a curator any (another subject's
        // item is NotFound, as on GET), and it records who discarded (#1699).
        if (string.IsNullOrEmpty(ctx.Subject))
        {
            // No subject: the caller can be neither an owner nor recorded as who discarded.
            return ctx.NotFound();
        }

        var actor = new StagedSubmissionActor(
            ctx.Subject, IsCurator(ctx) && !ctx.HasScope(SupervisedCuratorScope), IsSupervisor(ctx), IsAdmin(ctx));
        var outcome = await stagedSubmissionService.Discard(
            stagedSubmissionId, reason, actor, ct);
        return outcome switch
        {
            DiscardOutcome.Discarded => ctx.Accepted(),
            DiscardOutcome.NotFound => ctx.NotFound(),
            DiscardOutcome.NotPermitted => await ctx.Json(HttpStatusCode.Forbidden,
                new { Message = "This item is discarded by one of the submitter's supervisors, or an admin." }, ct),
            DiscardOutcome.AlreadyFinished => await ctx.Conflict(
                new { Message = "The staged submission is already committed or discarded." }, ct),
            DiscardOutcome.Conflict => await ctx.Json(HttpStatusCode.PreconditionFailed,
                new { Message = "The item changed while it was being discarded; read it again." }, ct),
            _ => ctx.InternalError()
        };
    }

    private static Task<HttpResponseData> WriteCommitOutcome(
        IHandlerContext ctx,
        StagedCommitOutcome outcome,
        CancellationToken ct)
    {
        var status = outcome.Outcome switch
        {
            // Returned is the success of a supervisor return (the committer only produces it from that command).
            StagedCommitOutcomeKind.Committed or StagedCommitOutcomeKind.AlreadyCommitted
                or StagedCommitOutcomeKind.AwaitingSupervisorReview or StagedCommitOutcomeKind.Returned
                => HttpStatusCode.Accepted,
            StagedCommitOutcomeKind.NotFound => HttpStatusCode.NotFound,
            StagedCommitOutcomeKind.Conflict => HttpStatusCode.PreconditionFailed,
            StagedCommitOutcomeKind.InProgress => HttpStatusCode.Conflict,
            StagedCommitOutcomeKind.NotPermitted => HttpStatusCode.Forbidden,
            StagedCommitOutcomeKind.Disabled => HttpStatusCode.NotFound,
            StagedCommitOutcomeKind.Rejected => HttpStatusCode.UnprocessableEntity,
            StagedCommitOutcomeKind.AlreadyExists or StagedCommitOutcomeKind.NotStaged
                or StagedCommitOutcomeKind.Cancelled => HttpStatusCode.Conflict,
            _ => HttpStatusCode.BadRequest
        };

        return ctx.Json(status, ToCommitOutcomeDto(outcome), ct);
    }

    private static StagedSubmissionCommitOutcomeDto ToCommitOutcomeDto(StagedCommitOutcome outcome) =>
        new()
        {
            Outcome = outcome.Outcome.ToString(),
            Kind = outcome.Kind?.ToString(),
            ParentId = outcome.ParentId,
            ChildId = outcome.ChildId,
            ParentCreated = outcome.ParentCreated,
            Message = outcome.Message,
            ClaimantId = outcome.ClaimantId,
            ClaimantKind = outcome.ClaimantKind?.ToString(),
            Urls = outcome.Urls?
                .Select(x => new StagedSubmissionCommitUrlDto { Url = x.Url, Outcome = x.Outcome.ToString(), Message = x.Message })
                .ToArray()
        };

    private static bool TryBuildDecision(
        StagedSubmissionCommitRequest? body,
        out StagedSubmissionDecision decision,
        out string error)
    {
        decision = new StagedSubmissionDecision();
        error = string.Empty;
        if (body is null)
        {
            error = "A commit body is required.";
            return false;
        }

        if (!Enum.TryParse<ContentKind>(body.Kind, ignoreCase: true, out var kind) || !Enum.IsDefined(kind))
        {
            error = "Unknown content kind.";
            return false;
        }

        var parent = body.Parent;
        if (kind == ContentKind.Film)
        {
            // A film is a one-off with no parent (the committer refuses one too): refuse it here with a clear outcome.
            if (parent is not null)
            {
                error = "A film has no parent.";
                return false;
            }

            decision = new StagedSubmissionDecision
            {
                Kind = kind,
                Language = body.LanguageDecision,
                Identity = body.IdentityDecision,
                Title = body.Edits?.Title,
                Description = body.Edits?.Description
            };
            return true;
        }

        if (parent is null)
        {
            error = "A parent is required: an existing id or a new draft name.";
            return false;
        }

        Guid? parentId = null;
        string? newParentName = null;
        switch (parent.Mode?.ToLowerInvariant())
        {
            case "existing" when parent.Id is { } id:
                parentId = id;
                break;
            case "new" when !string.IsNullOrWhiteSpace(parent.Draft?.Name):
                newParentName = parent.Draft!.Name!.Trim();
                break;
            default:
                error = "The parent must be mode existing with an id, or mode new with a draft name.";
                return false;
        }

        decision = new StagedSubmissionDecision
        {
            Kind = kind,
            ParentKind = ParentKindOf(kind),
            ParentId = parentId,
            NewParentName = newParentName,
            Language = body.LanguageDecision,
            Identity = body.IdentityDecision,
            Title = body.Edits?.Title,
            Description = body.Edits?.Description
        };
        return true;
    }

    /// <summary>
    /// The kind of parent a content kind files under (#1861): the commit body names only the kind and the parent, so the
    /// parent kind is derived. A news report files under a news organisation; a news show parent is not chosen here.
    /// </summary>
    private static StagedSubmissionParentKind? ParentKindOf(ContentKind kind) => kind switch
    {
        ContentKind.Episode => StagedSubmissionParentKind.Podcast,
        ContentKind.TvShowEpisode => StagedSubmissionParentKind.TvShow,
        ContentKind.NewsReport => StagedSubmissionParentKind.NewsOrganisation,
        _ => null
    };

    private static bool CanRead(IHandlerContext ctx, StagedSubmission submission) =>
        CanReadAny(ctx)
        || (!string.IsNullOrEmpty(ctx.Subject)
            && string.Equals(submission.Submitter.Subject, ctx.Subject, StringComparison.Ordinal));

    /// <summary>A supervisor (supervise or admin); a curate:supervised caller never is, even holding supervise.</summary>
    private static bool IsSupervisor(IHandlerContext ctx) =>
        !ctx.HasScope(SupervisedCuratorScope) && (ctx.HasScope(SuperviseScope) || IsAdmin(ctx));

    /// <summary>An admin may approve or return an item whoever its recorded supervisors are, as in Discovery.</summary>
    private static bool IsAdmin(IHandlerContext ctx) => ctx.HasScope("admin");

    /// <summary>A curator or supervisor is told who submitted an item (#1867).</summary>
    private static bool SeesSubmittedBy(IHandlerContext ctx) =>
        IsCurator(ctx) || ctx.HasScope(SuperviseScope);

    /// <summary>
    /// Reads any subject's item: a curator, or a supervisor (supervise, #1844) who reviews other people's Adds. A
    /// curate:supervised caller reads their own only, whatever else they hold.
    /// </summary>
    private static bool CanReadAny(IHandlerContext ctx) =>
        !ctx.HasScope(SupervisedCuratorScope) && (IsCurator(ctx) || ctx.HasScope(SuperviseScope));

    private static bool IsCurator(IHandlerContext ctx) =>
        ctx.HasScope(CuratorScope) || ctx.HasScope(SupervisedCuratorScope);

    private static bool IsTrue(string? value) =>
        string.Equals(value, "true", StringComparison.OrdinalIgnoreCase) || value == "1";
}
