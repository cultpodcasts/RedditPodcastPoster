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
    NewsShow,

    /// <summary>
    /// A TV show that was moved to a news show (#1770). Its key is <c>tv/{old TV show name}</c> (the old TV hub, as
    /// <see cref="TvShow"/>), but the value is <c>news/{organisation}/{show}</c>, not a bare name: the website redirects
    /// <c>/tv/{old}[/{id}]</c> to <c>/news/{organisation}/{show}[/{id}]</c>. Build it with
    /// <see cref="CatalogueRedirect.TvShowToNewsShow"/>.
    /// </summary>
    TvShowToNewsShow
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
        CatalogueRedirectKind.TvShowToNewsShow => "tv",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null)
    };

    public static string KeyFor(CatalogueRedirectKind kind, string name) => $"{RouteRoot(kind)}/{name}";

    /// <summary>
    /// The KV value the website reads for a TV show that became a news show: <c>news/{organisation}/{show}</c>
    /// (website <c>kv-redirect.ts</c>, names raw, never percent-encoded; neither may contain <c>/</c>).
    /// </summary>
    public static string NewsShowValue(string organisationName, string newsShowName) =>
        $"{RouteRoot(CatalogueRedirectKind.NewsOrganisation)}/{organisationName}/{newsShowName}";

    /// <summary>Key <c>tv/{oldTvShowName}</c> → value <c>news/{organisationName}/{newsShowName}</c> (#1770).</summary>
    public static CatalogueRedirect TvShowToNewsShow(string oldTvShowName, string organisationName, string newsShowName) =>
        new(CatalogueRedirectKind.TvShowToNewsShow, oldTvShowName, NewsShowValue(organisationName, newsShowName));

    public string Key => KeyFor(Kind, OldName);

    /// <summary>
    /// The key a redirect to <see cref="NewName"/> would have to start at to make a loop. For a
    /// <see cref="CatalogueRedirectKind.TvShowToNewsShow"/> the value already is a full key (<c>news/{org}/{show}</c>).
    /// </summary>
    public string NewKey => Kind == CatalogueRedirectKind.TvShowToNewsShow ? NewName : KeyFor(Kind, NewName);
}

/// <summary>A redirect read back from the KV namespace: the stored source key (as written) and its value.</summary>
public record LiveCatalogueRedirect(string Key, string Value);
