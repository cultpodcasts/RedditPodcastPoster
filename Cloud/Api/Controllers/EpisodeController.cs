using Microsoft.Azure.Functions.Worker;
using Microsoft.Azure.Functions.Worker.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Api.Configuration;
using Api;
using Api.Dtos.Extensions;
using Api.Factories;
using Api.Handlers.Episodes;
using Api.Models;
using Azure.Diagnostics;

namespace Api.Controllers;

public class EpisodeController(
    IGetEpisodeHandler getEpisodeHandler,
    IGetOutgoingEpisodesHandler getOutgoingEpisodesHandler,
    IGetAwaitingApprovalEpisodesHandler getAwaitingApprovalEpisodesHandler,
    IPostEpisodeHandler postEpisodeHandler,
    IPublishEpisodeHandler publishEpisodeHandler,
    IDeleteEpisodeHandler deleteEpisodeHandler,
    IPostEpisodeFilmMoveHandler postEpisodeFilmMoveHandler,
    IPostEpisodePodcastMoveHandler postEpisodePodcastMoveHandler,
    IPostEpisodeMergeHandler postEpisodeMergeHandler,
    IPostEpisodeTrailerAttachHandler postEpisodeTrailerAttachHandler,
    IPostEpisodeTvShowTrailerAttachHandler postEpisodeTvShowTrailerAttachHandler,
    IPostEpisodeYouTubeAlternateAttachHandler postEpisodeYouTubeAlternateAttachHandler,
    IPostEpisodeAttachRestoreHandler postEpisodeAttachRestoreHandler,
    IPostEpisodeTvShowMoveHandler postEpisodeTvShowMoveHandler,
    IPostEpisodeNewsMoveHandler postEpisodeNewsMoveHandler,
    IPostEpisodeNewsMovePreviewHandler postEpisodeNewsMovePreviewHandler,
    IPostEpisodeFilmMovePreviewHandler filmMovePreviewHandler,
    IPostEpisodeYouTubeAlternatePreviewHandler youTubeAlternatePreviewHandler,
    IClientPrincipalFactory clientPrincipalFactory,
    ILogger<EpisodeController> logger,
    IOptions<HostingOptions> hostingOptions,
    IMemoryProbeOrchestrator memoryProbeOrchestrator)
    : SupervisedDiscoveryHttpFunction(clientPrincipalFactory, hostingOptions, memoryProbeOrchestrator, logger)
{
    private const string? Route = "episode/{episodeId:guid}";
    private const string? PodcastIdentifierRoute = "episode/{podcastIdentifier}/{episodeId:guid}";
    // Rare fallback: App Service decodes %2F to '/', so names with '/' become
    // extra segments and miss PodcastIdentifierRoute (see #9290).
    private const string? PodcastIdentifierCatchAllRoute = "episode/{*podcastAndEpisode}";
    private const string? PodcastIdRoute = "episode/{podcastId:guid}/{episodeId:guid}";
    private const string? FilmMoveRoute = "episode/{podcastId:guid}/{episodeId:guid}/film";
    private const string? PodcastMoveRoute = "episode/{podcastId:guid}/{episodeId:guid}/podcast";
    private const string? MergeRoute = "episode/{podcastId:guid}/{episodeId:guid}/merge";
    private const string? TrailerAttachRoute = "episode/{podcastId:guid}/{episodeId:guid}/trailer";
    private const string? TvShowTrailerAttachRoute = "episode/{podcastId:guid}/{episodeId:guid}/tvshow-trailer";
    private const string? YouTubeAlternateAttachRoute = "episode/{podcastId:guid}/{episodeId:guid}/youtube-alternate";
    private const string? AttachRestoreRoute = "episode/{podcastId:guid}/{episodeId:guid}/undo-attach";
    private const string? TvShowMoveRoute = "episode/{podcastId:guid}/{episodeId:guid}/tvshow";
    private const string? NewsMoveRoute = "episode/{podcastId:guid}/{episodeId:guid}/news";
    private const string? NewsMovePreviewRoute = "episode/{podcastId:guid}/{episodeId:guid}/news/preview";


    [Function("PodcastNameEpisodeGet")]
    public Task<HttpResponseData> GetByPodcastIdentifier(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = PodcastIdentifierRoute)]
        HttpRequestData req,
        string podcastIdentifier,
        Guid episodeId,
        FunctionContext _,
        CancellationToken ct
    )
    {
        var podcastEpisodeGetRequest = Guid.TryParse(podcastIdentifier, out var podcastId)
            ? new PodcastEpisodeRequestWrapper(podcastId, episodeId)
            : new PodcastEpisodeRequestWrapper(podcastIdentifier, episodeId);
        // A supervised curator's MCP sign-in gets the proposable fields only.
        return HandleSupervisedDiscoveryRequest(
            req,
            ["curate"],
            podcastEpisodeGetRequest,
            getEpisodeHandler.Handle,
            getEpisodeHandler.HandleEditFields,
            Unauthorised,
            ct);
    }

    [Function("PodcastNameEpisodeGetSlash")]
    public Task<HttpResponseData> GetByPodcastIdentifierCatchAll(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = PodcastIdentifierCatchAllRoute)]
        HttpRequestData req,
        string podcastAndEpisode,
        FunctionContext _,
        CancellationToken ct
    )
    {
        if (!PodcastEpisodePathParser.TrySplitTrailingEpisodeId(
                podcastAndEpisode, out var podcastIdentifier, out var episodeId))
        {
            return Task.FromResult(req.CreateResponse(System.Net.HttpStatusCode.NotFound));
        }

        return GetByPodcastIdentifier(req, podcastIdentifier, episodeId, _, ct);
    }


    [Function("EpisodeGet")]
    public Task<HttpResponseData> GetByEpisodeId(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = Route)]
        HttpRequestData req,
        Guid episodeId,
        FunctionContext _,
        CancellationToken ct
    )
    {
        logger.LogWarning("{method}: Fetching episode by ID: {EpisodeId} without any podcast-identifier",
            nameof(GetByEpisodeId), episodeId);
        return HandleRequest(
            req,
            ["curate"],
            new PodcastEpisodeRequestWrapper(episodeId),
            getEpisodeHandler.Handle,
            Unauthorised,
            ct);
    }

    [Function("OutgoingEpisodesGet")]
    public Task<HttpResponseData> GetOutgoing(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "episodes/outgoing")]
        HttpRequestData req,
        FunctionContext _,
        CancellationToken ct
    )
    {
        return HandleRequest(
            req,
            ["curate"],
            getOutgoingEpisodesHandler.Handle,
            Unauthorised,
            ct);
    }

    [Function("AwaitingApprovalEpisodesGet")]
    public Task<HttpResponseData> GetAwaitingApproval(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "episodes/awaiting-approval")]
        HttpRequestData req,
        FunctionContext _,
        CancellationToken ct
    )
    {
        return HandleRequest(
            req,
            ["curate"],
            getAwaitingApprovalEpisodesHandler.Handle,
            Unauthorised,
            ct);
    }

    [Function("PodcastEpisodePatch")]
    public Task<HttpResponseData> Patch(
        [HttpTrigger(AuthorizationLevel.Anonymous, "patch", Route = PodcastIdRoute)]
        HttpRequestData req,
        Guid podcastId,
        Guid episodeId,
        FunctionContext _,
        [FromBody]
        Dtos.EpisodeChangeRequest episodeChangeRequest,
        CancellationToken ct
    )
    {
        return HandleRequest(
            req,
            ["curate"],
            new EpisodeChangeRequestWrapper(podcastId, episodeId, episodeChangeRequest.ToModel()),
            postEpisodeHandler.Handle,
            Unauthorised,
            ct);
    }

    [Function("EpisodePublish")]
    public Task<HttpResponseData> PublishEpisodeByEpisodeId(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "episode/publish/{episodeId:guid}")]
        HttpRequestData req,
        Guid episodeId,
        FunctionContext _,
        [FromBody]
        Dtos.EpisodePublishRequest episodePostRequest,
        CancellationToken ct
    )
    {
        return HandleRequest(
            req,
            ["curate"],
            new EpisodePublishRequestWrapper(null, episodeId, episodePostRequest.ToModel()),
            publishEpisodeHandler.Handle,
            Unauthorised,
            ct);
    }

    [Function("PodcastEpisodePublish")]
    public Task<HttpResponseData> Publish(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "episode/publish/{podcastId:guid}/{episodeId:guid}")]
        HttpRequestData req,
        Guid podcastId,
        Guid episodeId,
        FunctionContext _,
        [FromBody]
        Dtos.EpisodePublishRequest episodePostRequest,
        CancellationToken ct
    )
    {
        return HandleRequest(
            req,
            ["curate"],
            new EpisodePublishRequestWrapper(podcastId, episodeId, episodePostRequest.ToModel()),
            publishEpisodeHandler.Handle,
            Unauthorised,
            ct);
    }

    [Function("PodcastEpisodeDelete")]
    public Task<HttpResponseData> Delete(
        [HttpTrigger(AuthorizationLevel.Anonymous, "delete", Route = PodcastIdRoute)]
        HttpRequestData req,
        Guid podcastId,
        Guid episodeId,
        FunctionContext _,
        CancellationToken ct
    )
    {
        return HandleRequest(
            req,
            ["admin"],
            new PodcastEpisodeRequestWrapper(podcastId, episodeId),
            deleteEpisodeHandler.Handle,
            Unauthorised,
            ct);
    }

    /// <summary>Moves one podcast episode into a new Film (same id). Body: optional <c>title</c>.</summary>
    [Function("PodcastEpisodeMoveToFilm")]
    public Task<HttpResponseData> MoveToFilm(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = FilmMoveRoute)]
        HttpRequestData req,
        Guid podcastId,
        Guid episodeId,
        FunctionContext _,
        [FromBody]
        Dtos.EpisodeFilmMoveRequest? request,
        CancellationToken ct
    )
    {
        return HandleRequest(
            req,
            ["curate"],
            new EpisodeFilmMoveCommand(podcastId, episodeId, request.ToModel()),
            postEpisodeFilmMoveHandler.Handle,
            Unauthorised,
            ct);
    }

    /// <summary>
    /// Admin: moves one podcast episode into another podcast (same id / shortId). Body: exactly one of
    /// <c>targetPodcastId</c> or <c>targetPodcastName</c>. Neither podcast's show ids change.
    /// </summary>
    [Function("PodcastEpisodeMoveToPodcast")]
    public Task<HttpResponseData> MoveToPodcast(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = PodcastMoveRoute)]
        HttpRequestData req,
        Guid podcastId,
        Guid episodeId,
        FunctionContext _,
        [FromBody]
        Dtos.EpisodePodcastMoveRequest? request,
        CancellationToken ct
    )
    {
        return HandleRequest(
            req,
            ["admin"],
            new EpisodePodcastMoveCommand(podcastId, episodeId, request.ToModel()),
            postEpisodePodcastMoveHandler.Handle,
            Unauthorised,
            ct);
    }

    /// <summary>
    /// Merges one or more duplicate episodes into this target episode (same podcast). Body:
    /// <c>sourceEpisodeIds</c>. Service-link conflicts are 409; see <c>docs/merge-duplicate-episodes.md</c>.
    /// </summary>
    [Function("PodcastEpisodeMerge")]
    public Task<HttpResponseData> Merge(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = MergeRoute)]
        HttpRequestData req,
        Guid podcastId,
        Guid episodeId,
        FunctionContext _,
        [FromBody]
        Dtos.EpisodeMergeRequest? request,
        CancellationToken ct
    )
    {
        return HandleRequest(
            req,
            ["curate"],
            new EpisodeMergeCommand(podcastId, episodeId, request.ToModel()),
            postEpisodeMergeHandler.Handle,
            Unauthorised,
            ct);
    }

    /// <summary>
    /// Moves one podcast episode into a TV show as a TV episode (same id). Body: <c>tvShowId</c> or <c>tvShowName</c>,
    /// optional <c>createShow</c> + <c>publisher</c> (new show by name), optional <c>title</c>.
    /// </summary>
    [Function("PodcastEpisodeMoveToTvShow")]
    public Task<HttpResponseData> MoveToTvShow(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = TvShowMoveRoute)]
        HttpRequestData req,
        Guid podcastId,
        Guid episodeId,
        FunctionContext _,
        [FromBody]
        Dtos.EpisodeTvShowMoveRequest? request,
        CancellationToken ct
    )
    {
        return HandleRequest(
            req,
            ["curate"],
            new EpisodeTvShowMoveCommand(podcastId, episodeId, request.ToModel()),
            postEpisodeTvShowMoveHandler.Handle,
            Unauthorised,
            ct);
    }

    /// <summary>
    /// Moves one podcast episode to a news organisation as a news report (same id). Body: <c>newsOrganisationId</c> or
    /// <c>newsOrganisationName</c>, optional <c>createOrganisation</c> + <c>publisher</c> (new organisation by name).
    /// The podcast and its show ids are kept (docs/move-to-news.md).
    /// </summary>
    [Function("PodcastEpisodeMoveToNews")]
    public Task<HttpResponseData> MoveToNews(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = NewsMoveRoute)]
        HttpRequestData req,
        Guid podcastId,
        Guid episodeId,
        FunctionContext _,
        [FromBody]
        Dtos.EpisodeNewsMoveRequest? request,
        CancellationToken ct
    )
    {
        return HandleRequest(
            req,
            ["curate"],
            new EpisodeNewsMoveCommand(podcastId, episodeId, request.ToModel()),
            postEpisodeNewsMoveHandler.Handle,
            Unauthorised,
            ct);
    }

    /// <summary>
    /// Look-only trial run of <see cref="MoveToNews"/> with the same body (cultpodcasts/Api#501): a query that changes
    /// nothing, so the agent read permission <c>read:mcp</c> is accepted here and not on the write route.
    /// </summary>
    [Function("PodcastEpisodeMoveToNewsPreview")]
    public Task<HttpResponseData> PreviewMoveToNews(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = NewsMovePreviewRoute)]
        HttpRequestData req,
        Guid podcastId,
        Guid episodeId,
        FunctionContext _,
        [FromBody]
        Dtos.EpisodeNewsMoveRequest? request,
        CancellationToken ct
    )
    {
        return HandleRequest(
            req,
            ["curate", "read:mcp"],
            new EpisodeNewsMoveCommand(podcastId, episodeId, request.ToModel()),
            postEpisodeNewsMovePreviewHandler.Handle,
            Unauthorised,
            ct);
    }

    /// <summary>
    /// Attaches one podcast episode to an existing Film as a trailer; the episode row is then deleted.
    /// Body: <c>filmId</c>, optional <c>title</c>.
    /// </summary>
    [Function("PodcastEpisodeAttachAsTrailer")]
    public Task<HttpResponseData> AttachAsTrailer(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = TrailerAttachRoute)]
        HttpRequestData req,
        Guid podcastId,
        Guid episodeId,
        FunctionContext _,
        [FromBody]
        Dtos.EpisodeTrailerAttachRequest? request,
        CancellationToken ct
    )
    {
        return HandleRequest(
            req,
            ["curate"],
            new EpisodeTrailerAttachCommand(podcastId, episodeId, request.ToModel()),
            postEpisodeTrailerAttachHandler.Handle,
            Unauthorised,
            ct);
    }

    /// <summary>
    /// Attaches one podcast episode to a TV show as a trailer; the episode row is then deleted. Body: <c>tvShowId</c>,
    /// or <c>createShow</c> with <c>tvShowName</c> (and optional <c>publisher</c>), plus an optional <c>title</c>.
    /// </summary>
    [Function("PodcastEpisodeAttachAsTvShowTrailer")]
    public Task<HttpResponseData> AttachAsTvShowTrailer(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = TvShowTrailerAttachRoute)]
        HttpRequestData req,
        Guid podcastId,
        Guid episodeId,
        FunctionContext _,
        [FromBody]
        Dtos.EpisodeTvShowTrailerAttachRequest? request,
        CancellationToken ct
    )
    {
        return HandleRequest(
            req,
            ["curate"],
            new EpisodeTvShowTrailerAttachCommand(podcastId, episodeId, request.ToModel()),
            postEpisodeTvShowTrailerAttachHandler.Handle,
            Unauthorised,
            ct);
    }

    /// <summary>
    /// Attaches one podcast episode's YouTube upload to an existing catalogue item as an additional YouTube
    /// link (RPP #1411); the episode row is then deleted. Body: <c>targetKind</c>, <c>targetId</c>.
    /// </summary>
    [Function("PodcastEpisodeAttachYouTubeAlternate")]
    public Task<HttpResponseData> AttachYouTubeAlternate(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = YouTubeAlternateAttachRoute)]
        HttpRequestData req,
        Guid podcastId,
        Guid episodeId,
        FunctionContext _,
        [FromBody]
        Dtos.EpisodeYouTubeAlternateAttachRequest? request,
        CancellationToken ct
    )
    {
        var model = request.ToModel();
        if (model is null)
        {
            return HandleRequest(
                req,
                ["curate"],
                new { error = "Body must include targetId and targetKind (Film, NewsReport, TvShowEpisode or Episode)" },
                async (ctx, _, token) => await ctx.BadRequest(
                    Api.Dtos.ApiErrorResponse.Failure(
                        "Body must include targetId and targetKind (Film, NewsReport, TvShowEpisode or Episode)"),
                    token),
                Unauthorised,
                ct);
        }

        return HandleRequest(
            req,
            ["curate"],
            new EpisodeYouTubeAlternateAttachCommand(podcastId, episodeId, model),
            postEpisodeYouTubeAlternateAttachHandler.Handle,
            Unauthorised,
            ct);
    }

    /// <summary>
    /// Undoes an episode-to-catalogue attach (RPP #1876): saves the supplied dump row back and removes only that
    /// episode's alternate or trailer from the target. Admin only: it writes a client-supplied row. Returns a 202
    /// command outcome, never the episode or target.
    /// </summary>
    [Function("PodcastEpisodeUndoAttach")]
    public Task<HttpResponseData> UndoAttach(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = AttachRestoreRoute)]
        HttpRequestData req,
        Guid podcastId,
        Guid episodeId,
        FunctionContext _,
        [FromBody]
        Dtos.EpisodeAttachRestoreRequest? request,
        CancellationToken ct
    )
    {
        const string invalid =
            "Body must include attachKind (YouTubeAlternate, FilmTrailer or TvShowTrailer), a matching targetKind, targetId and the episode row";
        var model = request.ToModel();
        if (model is null)
        {
            return HandleRequest(
                req,
                ["admin"],
                new { error = invalid },
                async (ctx, _, token) => await ctx.BadRequest(Api.Dtos.ApiErrorResponse.Failure(invalid), token),
                Unauthorised,
                ct);
        }

        return HandleRequest(
            req,
            ["admin"],
            new EpisodeAttachRestoreCommand(podcastId, episodeId, model),
            postEpisodeAttachRestoreHandler.Handle,
            Unauthorised,
            ct);
    }

    /// <summary>Look-only trial run of <see cref="MoveToFilm"/> (#2167); changes nothing.</summary>
    [Function("PodcastEpisodeMoveToFilmPreview")]
    public Task<HttpResponseData> PreviewMoveToFilm(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "episode/{podcastId:guid}/{episodeId:guid}/film/preview")]
        HttpRequestData req,
        Guid podcastId,
        Guid episodeId,
        [FromBody] Dtos.EpisodeFilmMoveRequest? request,
        CancellationToken ct) =>
        HandleRequest(req, ["curate", "read:mcp"], new EpisodeFilmMoveCommand(podcastId, episodeId, request.ToModel()), filmMovePreviewHandler.Handle, Unauthorised, ct);

    /// <summary>Look-only trial run of <see cref="AttachYouTubeAlternate"/> (#2167); changes nothing.</summary>
    [Function("PodcastEpisodeAttachYouTubeAlternatePreview")]
    public Task<HttpResponseData> PreviewAttachYouTubeAlternate(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post",
            Route = "episode/{podcastId:guid}/{episodeId:guid}/youtube-alternate/preview")]
        HttpRequestData req,
        Guid podcastId,
        Guid episodeId,
        [FromBody] Dtos.EpisodeYouTubeAlternateAttachRequest? request,
        CancellationToken ct)
    {
        const string invalid = "Body must include targetId and targetKind (Film, NewsReport, TvShowEpisode or Episode)";
        var model = request.ToModel();
        return model is null
            ? HandleRequest(
                req,
                ["curate", "read:mcp"],
                invalid,
                async (ctx, message, token) =>
                    await ctx.BadRequest(Api.Dtos.ApiErrorResponse.Failure(message), token),
                Unauthorised,
                ct)
            : HandleRequest(
                req,
                ["curate", "read:mcp"],
                new EpisodeYouTubeAlternateAttachCommand(podcastId, episodeId, model),
                youTubeAlternatePreviewHandler.Handle,
                Unauthorised,
                ct);
    }
}
