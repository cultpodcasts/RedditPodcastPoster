namespace RedditPodcastPoster.EdgeApi.Identity;

/// <summary>
/// A Microsoft Entra token for the api Worker, in place of an Auth0 M2M token: the Functions' managed identity
/// (RPP #1918), used by the D1 search writer and the hero-curation calls (promotion POST and list GET), or a console
/// developer's Azure CLI sign-in (RPP #2023), used by the hero promotion only.
/// </summary>
public interface IApiWorkerIdentityToken
{
    /// <summary>
    /// <c>entra:Scope</c> is an <c>api://</c> scope, so <see cref="GetToken"/> must be used. There is no fallback to Auth0 when it fails.
    /// </summary>
    bool IsEnabled { get; }

    /// <summary>A token for <c>entra:Scope</c>, cached in memory; nothing is persisted.</summary>
    Task<string> GetToken(CancellationToken cancellationToken);
}

/// <summary>The default, for a host with neither managed identity nor console sign-in: callers stay on Auth0.</summary>
public sealed class NoApiWorkerIdentityToken : IApiWorkerIdentityToken
{
    public bool IsEnabled => false;

    public Task<string> GetToken(CancellationToken cancellationToken) =>
        throw new InvalidOperationException("No Entra sign-in is used in this host.");
}
