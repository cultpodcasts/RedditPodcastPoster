using Microsoft.Azure.Functions.Worker;
using Microsoft.Azure.Functions.Worker.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Api.Configuration;
using Api.Factories;
using Api.Handlers.Films;
using Api.Models;
using Azure.Diagnostics;

namespace Api.Controllers;

public class FilmCandidatesController(
    IGetFilmCandidatesHandler getFilmCandidatesHandler,
    IClientPrincipalFactory clientPrincipalFactory,
    ILogger<FilmCandidatesController> logger,
    IOptions<HostingOptions> hostingOptions,
    IMemoryProbeOrchestrator memoryProbeOrchestrator)
    : MemoryProbedHttpBaseClass(clientPrincipalFactory, hostingOptions, memoryProbeOrchestrator, logger)
{
    /// <summary>
    /// Existing films ranked for an episode (#2058). Query: <c>q</c> (text, or a film, IMDb or TMDB id; blank uses the
    /// episode's title) and <c>limit</c> (default 10, at most 200).
    /// </summary>
    [Function("EpisodeFilmCandidatesGet")]
    public Task<HttpResponseData> Get(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get",
            Route = "episode/{podcastId:guid}/{episodeId:guid}/film-candidates")]
        HttpRequestData req,
        Guid podcastId,
        Guid episodeId,
        CancellationToken ct) =>
        HandleRequest(
            req,
            ["curate"],
            new FilmCandidatesQuery(podcastId, episodeId),
            getFilmCandidatesHandler.Handle,
            Unauthorised,
            ct);
}
