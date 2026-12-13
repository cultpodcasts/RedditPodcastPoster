namespace RedditPodcastPoster.CloudflareRedirect.Models;

/// <summary>The catalogue kinds whose public hub or page is addressed by name, as <c>/{root}/{name}</c>.</summary>
public enum CatalogueRedirectKind
{
    NewsOrganisation,
    TvShow,
    Film,

    /// <summary>
    /// A news show (#1414). Its key is <c>newsshow/{old}</c>, not <c>news/{org}/{show}</c>: a news show name is globally
    /// unique, so the key does not depend on the owning organisation (which may itself be renamed).
    /// </summary>
    NewsShow
}

/// <summary>
/// A rename of a news organisation, TV show, film or news show. It is stored in the same Cloudflare KV namespace as
/// <see cref="PodcastRedirect"/>. Podcast keys are the bare old name. These keys carry the website's route root, for
/// example <c>tv/Old Name</c> → <c>New Name</c>. A podcast name cannot contain <c>/</c>, so the two never collide.
/// </summary>
public record CatalogueRedirect(CatalogueRedirectKind Kind, string OldName, string NewName)
{
    /// <summary>The website route root, or for <see cref="CatalogueRedirectKind.NewsShow"/> the key namespace (<c>newsshow</c> is not a route root).</summary>
    public static string RouteRoot(CatalogueRedirectKind kind) => kind switch
    {
        CatalogueRedirectKind.NewsOrganisation => "news",
        CatalogueRedirectKind.TvShow => "tv",
        CatalogueRedirectKind.Film => "film",
        CatalogueRedirectKind.NewsShow => "newsshow",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null)
    };

    public static string KeyFor(CatalogueRedirectKind kind, string name) => $"{RouteRoot(kind)}/{name}";

    public string Key => KeyFor(Kind, OldName);

    public string NewKey => KeyFor(Kind, NewName);
}
