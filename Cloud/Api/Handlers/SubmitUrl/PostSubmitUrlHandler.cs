using System.Net;
using Microsoft.Azure.Functions.Worker.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Api.Dtos;
using Api.Models;
using Api.Services.Discovery;
using Api.Services.SubmitUrl;
using RedditPodcastPoster.Models.StagedSubmissions;
using RedditPodcastPoster.UrlSubmission.Staging;

namespace Api.Handlers.SubmitUrl;

public class PostSubmitUrlHandler(
    ISubmitUrlService submitUrlService,
    IOptions<SubmitStagingOptions> submitStaging,
    ILogger<PostSubmitUrlHandler> logger) : IPostSubmitUrlHandler
{
    /// <summary>The Auth0 permission of a caller who may submit but not curate (the website Submitter).</summary>
    private const string SubmitPermission = "submit";

    /// <summary>The refusal of a supervised curator's submit while submitStaging is off (#2021).</summary>
    public const string SupervisedStagingOffMessage =
        "Supervised submissions are unavailable: staging is off, so nothing can be held for supervisor review.";

    public async Task<HttpResponseData> Handle(
        IHandlerContext ctx,
        Api.Models.SubmitUrlRequest submitUrlModel,
        CancellationToken c)
    {
        // #2021: a supervised curator also holds curate, so curate:supervised decides. They never write to the catalogue
        // here: their submit is staged, and with staging off there is nowhere to hold it, so it is refused.
        var supervised = ctx.HasScope(DiscoveryPermissions.CurateSupervised);
        var curator = ctx.HasScope(DiscoveryPermissions.Curate) && !supervised;
        if (supervised && submitStaging.Value is not { Enabled: true })
        {
            return await ctx.BadRequest(
                new SubmitDispositionResponse(null, rejected: true, message: SupervisedStagingOffMessage), c);
        }

        // #1416: only a curator resolves a service-link conflict; the flag never comes from the body.
        submitUrlModel.CanResolveServiceLinkConflict = curator;
        // #2339: a full curator's own submit wins over an item already waiting for the link.
        submitUrlModel.SupersedingCurator = curator && !string.IsNullOrWhiteSpace(ctx.Subject) ? ctx.Subject : null;
        // #1864: with staging on, only a curator may skip it. Anyone else is staged whatever the X-Submit-Staging header
        // says (absent, 0 or 1); a curator keeps the header opt-in. With the flag off nothing changes for them.
        if (submitStaging.Value is { Enabled: true } && !curator)
        {
            submitUrlModel.StageRequested = true;
        }

        // #1813: a header-on submit is staged under the caller's own subject, with the permission the token grants. No
        // subject means no attribution, which the service refuses rather than submitting immediately.
        submitUrlModel.StagingSubmitter = submitUrlModel.StageRequested && !string.IsNullOrWhiteSpace(ctx.Subject)
            ? new StagedSubmissionSubmitter
            {
                Subject = ctx.Subject,
                Permission = supervised
                    ? DiscoveryPermissions.CurateSupervised
                    : curator ? DiscoveryPermissions.Curate : SubmitPermission,
                Supervised = supervised
            }
            : null;
        var result = await submitUrlService.SubmitAsync(submitUrlModel, c);
        return result.Status switch
        {
            SubmitUrlStatus.Staged =>
                await ctx.Ok(SubmitUrlStagedResponse.From(result.Staged!), c),
            SubmitUrlStatus.AlreadyAwaitingReview =>
                await ctx.Conflict(new { message = result.Message }, c),
            SubmitUrlStatus.Ok =>
                await ctx.Ok(SubmitUrlResponse.Successful(result.Result!), c),
            SubmitUrlStatus.LanguageDecisionRequired =>
                await ctx.Ok(SubmitUrlResponse.DecisionRequired(result.Result!.LanguageHold!), c),
            SubmitUrlStatus.IdentityDecisionRequired =>
                await ctx.Ok(SubmitUrlResponse.IdentityDecisionRequired(result.Result!.IdentityHold!), c),
            SubmitUrlStatus.ServiceLinkConflictDecisionRequired =>
                await ctx.Ok(SubmitUrlResponse.ServiceLinkConflictDecisionRequired(
                    result.Result!.ServiceLinkConflict!, result.Result.Podcast?.Id), c),
            SubmitUrlStatus.Cancelled =>
                await ctx.Ok(SubmitUrlResponse.CancelledResponse(), c),
            SubmitUrlStatus.PodcastNotFound =>
                await ctx.NotFound(new { message = result.Message }, c),
            SubmitUrlStatus.ParentNotFound =>
                await ctx.NotFound(new { message = result.Message }, c),
            SubmitUrlStatus.BadRequest =>
                await ctx.BadRequest(new { message = result.Message }, c),
            SubmitUrlStatus.RedirectConflict =>
                await ctx.Conflict(
                    new
                    {
                        message = result.Message,
                        retryable = false,
                        redirectKey = result.Result?.NameRedirectRefusal?.RedirectKey,
                        redirectTarget = result.Result?.NameRedirectRefusal?.RedirectTarget
                    },
                    c),
            SubmitUrlStatus.FilmNameConflict =>
                await ctx.Conflict(
                    new
                    {
                        message = result.Message,
                        retryable = false,
                        filmId = result.Result?.FilmNameConflict?.FilmId,
                        filmName = result.Result?.FilmNameConflict?.FilmName
                    },
                    c),
            SubmitUrlStatus.RedirectCheckUnavailable =>
                await ctx.Json(HttpStatusCode.ServiceUnavailable, new { message = result.Message, retryable = true }, c),
            SubmitUrlStatus.Rejected =>
                await ctx.BadRequest(
                    new SubmitDispositionResponse(
                        result.Result?.ContentKind,
                        rejected: true,
                        message: result.Result?.RejectionMessage),
                    c),
            SubmitUrlStatus.RequiresCurator =>
                await ctx.Json(
                    HttpStatusCode.UnprocessableEntity,
                    new SubmitDispositionResponse(result.Result?.ContentKind, requiresCurator: true),
                    c),
            SubmitUrlStatus.Conflict when result.ContentKind != null && result.AmbiguousPodcasts != null =>
                await ctx.Conflict(
                    new AmbiguousParentConflict(result.ContentKind, result.ParentName, result.AmbiguousPodcasts),
                    c),
            SubmitUrlStatus.Conflict when result.AmbiguousPodcasts != null =>
                await ctx.Conflict(result.AmbiguousPodcasts, c),
            SubmitUrlStatus.Conflict =>
                await ctx.Conflict(ApiErrorResponse.Failure("Podcast name is ambiguous"), c),
            SubmitUrlStatus.Failed =>
                await ctx.InternalError(SubmitUrlResponse.Failure(result.Message ?? "Failure"), c),
            _ => LogAndFail(ctx)
        };
    }

    private HttpResponseData LogAndFail(IHandlerContext ctx)
    {
        logger.LogError("Submit url failed with unexpected status.");
        return ctx.InternalError();
    }
}
