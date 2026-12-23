namespace RedditPodcastPoster.EdgeApi.Identity;

/// <summary>
/// The Microsoft Entra token the Functions send to the api Worker in place of an Auth0 M2M token (RPP #1918).
/// The D1 search writer and the hero-curation calls (promotion POST and list GET) use it.
/// </summary>
public interface IApiWorkerIdentityToken
{
    /// <summary>
    /// <c>entra:Scope</c> is an <c>api://</c> scope, so <see cref="GetToken"/> must be used. There is no fallback to Auth0 when it fails.
    /// </summary>
    bool IsEnabled { get; }

    /// <summary>A token for <c>entra:Scope</c>. Azure.Identity caches it; nothing is persisted.</summary>
    Task<string> GetToken(CancellationToken cancellationToken);
}

/// <summary>The default, for consoles and any host without managed identity: callers stay on Auth0.</summary>
public sealed class NoApiWorkerIdentityToken : IApiWorkerIdentityToken
{
    public bool IsEnabled => false;

    public Task<string> GetToken(CancellationToken cancellationToken) =>
        throw new InvalidOperationException("Managed identity is not used in this host.");
}
