using RedditPodcastPoster.CloudflareRedirect.Models;

namespace RedditPodcastPoster.CloudflareRedirect.Services;

public interface IRedirectService
{
    public Task<bool> CreatePodcastRedirect(PodcastRedirect podcastRedirect);

    /// <summary>
    /// Removes the redirect only while it still points where <paramref name="podcastRedirect"/> says, for a merge that
    /// is undone. True when there is nothing left to remove; false when the KV delete failed.
    /// </summary>
    public Task<bool> RemovePodcastRedirect(PodcastRedirect podcastRedirect);

    /// <summary>
    /// Read-only form of the <see cref="CreatePodcastRedirect"/> loop rule, so a caller can refuse before writing
    /// anything and write the redirect last.
    /// </summary>
    public Task<bool> IsPodcastRedirectSafe(PodcastRedirect podcastRedirect);

    /// <summary>
    /// Records <c>{root}/{old}</c> → <c>{new}</c>, with the same safety rule as <see cref="CreatePodcastRedirect"/>.
    /// Returns false, and writes nothing, when an existing redirect of the same kind starts at the new name, because
    /// that would make a loop. Throws when the KV write itself fails.
    /// </summary>
    public Task<bool> CreateCatalogueRedirect(CatalogueRedirect redirect);

    /// <summary>
    /// Read-only form of the <see cref="CreateCatalogueRedirect"/> loop rule, so a caller can refuse a rename before
    /// writing anything and write the redirect last.
    /// </summary>
    public Task<bool> IsCatalogueRedirectSafe(CatalogueRedirect redirect);

    /// <summary>
    /// The live redirect whose source key is <c>{root}/{name}</c> for <paramref name="kind"/> (compared ignoring case,
    /// the same read and rule as <see cref="IsCatalogueRedirectSafe"/>), or null when the name is not a redirect source.
    /// A creator calls it so a new entity does not take a name whose URLs already redirect elsewhere. Throws when the KV
    /// read fails: the caller must refuse rather than create blindly.
    /// </summary>
    public Task<LiveCatalogueRedirect?> FindLiveCatalogueRedirect(CatalogueRedirectKind kind, string name);

    /// <summary>
    /// After a TV show moved to a news show (<paramref name="moved"/> is
    /// <see cref="CatalogueRedirect.TvShowToNewsShow"/>), repoints every <c>tv/*</c> rename key whose bare value is the
    /// old TV show name, or names a key already repointed, so a longer chain tv/X -> A -> B resolves too (a chain <c>tv/A</c> → <c>B</c>, with <c>tv/B</c> now → <c>news/{org}/{show}</c>) to the news
    /// value, so <c>/tv/A</c> and <c>/tv/A/{id}</c> reach the news show in one hop (#1774). The name match ignores case,
    /// like the loop guard. One list pass; the moved key itself, a key that would point at itself and a key that already
    /// has the news value are left alone, so a re-run writes nothing. Returns the keys written. Throws when the KV
    /// write fails. Inherited limits: the list has no cursor handling and the write is one bulk call against KV's
    /// 10,000-pair cap, as for the other redirect operations.
    /// </summary>
    public Task<IReadOnlyList<string>> RepointTvRedirects(CatalogueRedirect moved);
}
