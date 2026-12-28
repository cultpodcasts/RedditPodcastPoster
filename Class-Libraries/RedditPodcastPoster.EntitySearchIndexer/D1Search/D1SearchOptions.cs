namespace RedditPodcastPoster.EntitySearchIndexer.D1Search;

/// <summary>
/// The D1 search sync (epic #1312, SP-2.1 #1321), configuration section <c>d1Search</c>: the <b>production</b> D1
/// search index, reached through the api Worker's <c>POST /search/admin/docs</c> with an Auth0 M2M token for the prod
/// tenant's <c>search-index-writer</c> app. There are only production Functions, so there is one index and no preview
/// target (Jon, 17 Nov 2026). The endpoint, Auth0 domain and audience are reused from the existing <c>api</c> and
/// <c>auth0client</c> sections. The only D1-specific secrets are <see cref="ClientId"/> and <see cref="ClientSecret"/>
/// (Functions: Key Vault <c>SearchIndex-Writer-ClientId</c> / <c>-ClientSecret</c> via bicep, SP-2.5 #1460).
/// </summary>
public sealed class D1SearchOptions
{
    /// <summary>
    /// The Functions switch (<c>d1SearchProductionEnabled</c> in bicep, off until Jon's OK): when off the Functions
    /// send nothing. The <c>D1SearchReconcile</c> console does not use this; it is dry unless <c>--write</c>.
    /// </summary>
    public bool Enabled { get; set; }

    /// <summary>
    /// #1706: send the parent podcast's <c>podcastSpotifyId</c> and <c>podcastYouTubeId</c> on episode documents.
    /// <b>Default true</b> (Jon, 23 Dec 2026): Api migration <c>0007_podcast_ids.sql</c> is applied and the Worker that
    /// accepts the keys is live (Api PR #384). The Worker's upsert writes every column, so a writer that leaves the keys
    /// out writes NULL over them: the default is on so that no console needs its own setting. Off leaves both keys out
    /// of every request body (Functions, the <c>D1SearchReconcile</c> console and the rebuild load alike). Functions:
    /// bicep <c>d1SearchSendPodcastIds</c>; console: <c>d1Search:SendPodcastIds</c>.
    /// </summary>
    public bool SendPodcastIds { get; set; } = true;

    public string ClientId { get; set; } = string.Empty;
    public string ClientSecret { get; set; } = string.Empty;

    /// <summary>
    /// How far back the hourly drip (<see cref="D1SearchChangeFeed"/>) looks for changed playables, by Cosmos
    /// <c>_ts</c>. Larger than the hour between runs so a late or failed run is covered by the next one; replays
    /// are harmless (the Worker's <c>modifiedAt</c> guard makes an equal upsert a no-op retry).
    /// </summary>
    public int DripLookbackMinutes { get; set; } = 180;

    /// <summary>Delay before the single retry of a retryable write failure (429, 5xx, network).</summary>
    public int RetryDelayMilliseconds { get; set; } = 2000;

    /// <summary>The weekly reconcile (SP-2.2 #1322), section <c>d1Search:Reconcile</c>.</summary>
    public D1SearchReconcileOptions Reconcile { get; set; } = new();

    /// <summary>The on-demand rebuild (SP-2.3 #226), section <c>d1Search:Rebuild</c>.</summary>
    public D1SearchRebuildOptions Rebuild { get; set; } = new();
}

/// <summary>
/// The <c>D1SearchReconcile --rebuild</c> console mode (SP-2.3 #226): a rare, on-demand rebuild of the D1 search index
/// from Cosmos into shadow tables, swapped in with one transaction (Jon, 20 Nov 2026: for drift or corruption, a few
/// times a year, never scheduled). For the console these live in <c>appsettings.json</c>.
/// </summary>
public sealed class D1SearchRebuildOptions
{
    /// <summary>
    /// How far each of the new index's counts may differ from what the console loaded. The hourly drip and the push
    /// path keep writing to both indexes during the load, so a few extra or removed documents are expected.
    /// </summary>
    public int Tolerance { get; set; } = 50;

    /// <summary>
    /// The swap's <c>maxShrink</c>: the Worker refuses a new index smaller than the live one by more than this share.
    /// Deliberately not <see cref="D1SearchReconcileOptions.DriftThreshold"/>: a rebuild is the fix when the live index
    /// has drifted (often bloated with orphans), so the new index may rightly be much smaller. The real size gate is
    /// the Cosmos counts (<see cref="Tolerance"/>); this only stops a catastrophically short load. The drift
    /// threshold still gates the post-swap reconcile, so a bad new index is swapped back.
    /// </summary>
    public double MaxShrink { get; set; } = 0.5;

    /// <summary>
    /// Searches run against the new index straight after the swap; each must find something or the console swaps the
    /// old index back. Empty means <see cref="DefaultSampleQueries"/>. At most 10.
    /// </summary>
    public string[] SampleQueries { get; set; } = [];

    public static IReadOnlyList<string> DefaultSampleQueries { get; } = ["cult", "scientology", "podcast"];

    public IReadOnlyList<string> EffectiveSampleQueries =>
        SampleQueries.Where(q => !string.IsNullOrWhiteSpace(q)).Take(10).ToArray() is { Length: > 0 } configured
            ? configured
            : DefaultSampleQueries;
}

/// <summary>
/// The weekly Cosmos-to-D1 reconcile (SP-2.2 #1322). <b>Dry-run by default:</b> the timer patches the index only when
/// <see cref="Write"/> is true (false by default, Jon's call), and never when the drift is above
/// <see cref="DriftThreshold"/>. The initial backfill runs from the <c>D1SearchReconcile</c> console with
/// <c>--write --allow-drift</c>.
/// </summary>
public sealed class D1SearchReconcileOptions
{
    /// <summary>The timer may patch the index. When false (the default) it reports only.</summary>
    public bool Write { get; set; }

    /// <summary>
    /// The share of the index (missing + stale + orphans, over the larger of D1 and Cosmos) above which the reconcile
    /// refuses to patch: that much drift means something is broken, and the fix is a full rebuild (SP-2.3) or a
    /// deliberate backfill (the console's <c>--allow-drift</c>), not a quiet weekly patch.
    /// For the console this lives in <c>appsettings.json</c>, not user secrets.
    /// </summary>
    public double DriftThreshold { get; set; } = 0.05;

    /// <summary>
    /// #1479: the most eligible ids missing from D1 outside the <c>_ts</c> window an incremental run will read from
    /// Cosmos by id. Above this (or above the drift budget, <see cref="DriftThreshold"/> of the index) the run stops
    /// with <c>NeedsFullScan</c> and asks for <c>--full</c>, which streams the catalogue instead of holding thousands
    /// of documents read one chunk at a time. A gap of one chunk (100 ids) is always read.
    /// </summary>
    public int MaxMissingOutsideWindow { get; set; } = 1000;
}
