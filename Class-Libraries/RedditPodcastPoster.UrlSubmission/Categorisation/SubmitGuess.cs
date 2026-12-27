namespace RedditPodcastPoster.UrlSubmission.Categorisation;

/// <summary>
/// How sure the staged-submit best guess is (#1211 / #1680, proposal §3.3). The Add dialog preselects the guessed
/// kind at every level; Low and Medium make the curator confirm it.
/// </summary>
public enum SubmitGuessConfidence
{
    Low = 0,
    Medium,
    High
}

/// <summary>
/// What the owner lookup (<see cref="Services.IEpisodeUrlRouter.RouteByOwner"/>) found for the URL, as evidence
/// for <see cref="SubmitContentClassifier.Guess"/>.
/// </summary>
public enum SubmitGuessOwner
{
    /// <summary>No owner lookup ran (not a Spotify / Apple / YouTube URL, or the caller has not looked).</summary>
    NotLooked = 0,

    /// <summary>A Spotify / Apple / YouTube URL whose show or channel no podcast or catalogue parent owns.</summary>
    Unrecognised,

    /// <summary>An existing podcast owns the show or channel.</summary>
    Podcast,

    /// <summary>An existing TV show owns the channel.</summary>
    TvShow,

    /// <summary>An existing news organisation owns the channel.</summary>
    NewsOrganisation,

    /// <summary>An existing news show owns the channel (#1616).</summary>
    NewsShow
}

/// <summary>
/// Inputs to <see cref="SubmitContentClassifier.Guess"/>. <see cref="Signals"/> are exactly what
/// <see cref="SubmitContentClassifier.Classify"/> reads; the other members are read-only lookups the caller
/// already ran (owner route, publisher name match). Nothing here fetches or writes.
/// </summary>
/// <param name="Signals">The classifier signals (<see cref="SubmitContentClassifier.FromSubmission"/>).</param>
/// <param name="Owner">The owner-route outcome for a podcast-platform URL.</param>
/// <param name="PublisherMatchesNewsOrganisation">The scraped publisher is the name of an existing news organisation.</param>
public sealed record SubmitGuessEvidence(
    SubmitClassificationSignals Signals,
    SubmitGuessOwner Owner = SubmitGuessOwner.NotLooked,
    bool PublisherMatchesNewsOrganisation = false);

/// <summary>
/// The staged-submit best guess: the kind to preselect (a <see cref="SubmitClassification"/> content kind;
/// <see cref="SubmitClassification.Episode"/> is a podcast episode), how sure it is, why, and the other kinds the
/// Add dialog should offer first. A rejected URL is returned with <see cref="Reject"/> and is never staged.
/// </summary>
public sealed record SubmitGuess(
    string ContentKind,
    SubmitGuessConfidence Confidence,
    IReadOnlyList<string> Reasons,
    IReadOnlyList<string> Alternatives,
    bool Reject = false,
    string? RejectionMessage = null,
    bool RequiresCurator = false)
{
    internal static SubmitGuess Of(
        string contentKind,
        SubmitGuessConfidence confidence,
        string reason,
        params string[] alternatives) =>
        new(contentKind, confidence, [reason], alternatives);

    internal static SubmitGuess Rejected(string contentKind, string reason, string? message) =>
        new(contentKind, SubmitGuessConfidence.High, [reason], [], Reject: true, RejectionMessage: message);
}

/// <summary>Stable reason codes on <see cref="SubmitGuess.Reasons"/> (stored on the staged document, shown in the dialog).</summary>
public static class SubmitGuessReasons
{
    public const string BbcNewsPage = "bbcNewsPage";
    public const string NetflixTitleHub = "netflixTitleHub";
    public const string DiscoveryPlusShowHub = "discoveryPlusShowHub";
    public const string Rejected = "rejected";
    public const string OwnerPodcast = "ownerPodcast";
    public const string OwnerTvShow = "ownerTvShow";
    public const string OwnerNewsOrganisation = "ownerNewsOrganisation";
    public const string OwnerNewsShow = "ownerNewsShow";
    public const string YouTubeNewsStation = "youTubeNewsStation";
    public const string NewsSignal = "newsSignal";

    /// <summary>A BBC <c>/news/av-embeds/</c> media embed (iPlayer catalogue, not rejected) that the classifier files as news.</summary>
    public const string BbcNewsMediaEmbed = "bbcNewsMediaEmbed";
    public const string BbcSoundsPlay = "bbcSoundsPlay";
    public const string ScrapedShowName = "scrapedShowName";
    public const string IplayerEpisode = "iplayerEpisode";
    public const string MadeAsFilm = "madeAsFilm";
    public const string VimeoRequiresCurator = "vimeoRequiresCurator";
    public const string PublisherMatchesNewsOrganisation = "publisherMatchesNewsOrganisation";
    public const string UnrecognisedPlatformOwner = "unrecognisedPlatformOwner";
    public const string NoSignals = "noSignals";
}
