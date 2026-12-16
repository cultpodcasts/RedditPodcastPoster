namespace Api.Services.Podcasts;

/// <summary>
/// TEMPORARY (#1842, part of #1668): settings of the <c>Prefer: respond-async</c> compatibility shim on
/// <c>POST podcast/index/{name}/backlog</c>. Bound from the <c>backlogConfirmSyncShim</c> section
/// (app settings <c>backlogConfirmSyncShim__Enabled</c> and <c>backlogConfirmSyncShim__MaxEpisodes</c>).
/// Removal: see <see cref="BacklogConfirmSyncShimRules.RemovalCondition"/>.
/// </summary>
public class BacklogConfirmSyncShimOptions
{
    public const string Section = "backlogConfirmSyncShim";

    /// <summary>
    /// Default <see cref="MaxEpisodes"/>: half of <see cref="BacklogConfirmJobRules.InitialBatchSize"/>. One on-demand run
    /// of a whole batch can already hit the on-demand budget (the job halves and retries it), so the inline path stays
    /// well inside it. The cap bounds work, not wall-clock time: the on-demand budget (150 s) can still outlast Cloudflare's ~100 s proxy timeout.
    /// </summary>
    public const int DefaultMaxEpisodes = 25;

    /// <summary>Off switch: false disables the shim entirely, so the route always answers 202 as in #1668.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// The largest kept preview (episodes) the shim confirms inline; a larger one answers 202. Zero or negative means the
    /// default. The size is read from the preview hand-off header, so a confirm with no live preview is never inline.
    /// </summary>
    public int MaxEpisodes { get; set; } = DefaultMaxEpisodes;

    public int EffectiveMaxEpisodes => MaxEpisodes > 0 ? MaxEpisodes : DefaultMaxEpisodes;
}

/// <summary>Stable names of the TEMPORARY backlog-confirm sync shim (#1842). App Insights keys off <see cref="LogPrefix"/>.</summary>
public static class BacklogConfirmSyncShimRules
{
    /// <summary>The ONE log prefix of every shim line. Hits mean an old caller (no Prefer header) was considered; 'running inline' is one actually served. Callers that send Prefer: respond-async or a disabled shim never log under it, so zero 'running inline' hits means it can go.</summary>
    public const string LogPrefix = "BacklogConfirmSyncShim:";

    /// <summary>Removal ticket (delete the shim, its options, tests and docs section when the condition holds).</summary>
    public const string RemovalTicket = "cultpodcasts/RedditPodcastPoster#1858";

    public const string RemovalCondition =
        "Remove when the Api Worker (cultpodcasts/Api#388) and the website (cultpodcasts/website#779) both send " +
        "'Prefer: respond-async' and follow the 202 + poll flow, and App Insights shows no '" + LogPrefix + " running inline' lines.";
}
