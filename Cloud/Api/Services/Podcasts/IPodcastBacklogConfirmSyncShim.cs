using Api.Models;

namespace Api.Services.Podcasts;

/// <summary>
/// TEMPORARY (#1842, part of #1668). Compatibility shim for the backlog confirm: when the caller did not send
/// <c>Prefer: respond-async</c> and the kept preview is small, runs the confirm inline and returns the old synchronous
/// outcome. Returns null whenever the route must take the durable-job path (202, or the unchanged 409 / 400 / 404), so
/// the shim never changes any answer except the old small synchronous 200. Removal condition:
/// <see cref="BacklogConfirmSyncShimRules.RemovalCondition"/>.
/// </summary>
public interface IPodcastBacklogConfirmSyncShim
{
    /// <returns>The inline outcome, or null when the durable-job path must handle the request.</returns>
    Task<PodcastIndexResult?> TryRunAsync(PodcastBacklogIndexRequest request, CancellationToken cancellationToken);
}
