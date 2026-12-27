using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Models.News;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.Models.TvShows;
using RedditPodcastPoster.UrlSubmission.Models;
using RedditPodcastPoster.UrlSubmission.Services;

namespace RedditPodcastPoster.UrlSubmission.Categorisation;

/// <summary>Whether the proposed parent already exists, would be created on Add, or needs the curator to pick one.</summary>
public enum SubmitProposedParentMode
{
    Existing = 0,
    New,
    Ambiguous
}

/// <summary>The parent container a staged item would be filed under.</summary>
public enum SubmitProposedParentKind
{
    Podcast = 0,
    TvShow,
    NewsOrganisation,
    NewsShow
}

/// <summary>An existing parent row offered to the curator.</summary>
public sealed record SubmitParentCandidate(Guid Id, string Name, bool Removed)
{
    public static SubmitParentCandidate Of(Publisher parent) => new(parent.Id, parent.Name, parent.IsRemoved());
}

/// <summary>
/// The parent proposed for a staged item (#1211 / #1680, proposal §3.3). <see cref="Existing"/> is set for
/// <see cref="SubmitProposedParentMode.Existing"/>; <see cref="Candidates"/> for
/// <see cref="SubmitProposedParentMode.Ambiguous"/>; <see cref="DraftName"/> for
/// <see cref="SubmitProposedParentMode.New"/> (null when no name could be derived, so the dialog asks for one).
/// A removed existing parent is still proposed, flagged <see cref="SubmitParentCandidate.Removed"/>, because the
/// submit path refuses it the same way today and the curator needs to see why.
/// </summary>
public sealed record SubmitProposedParent(
    SubmitProposedParentMode Mode,
    SubmitProposedParentKind Kind,
    SubmitParentCandidate? Existing = null,
    string? DraftName = null,
    IReadOnlyList<SubmitParentCandidate>? Candidates = null)
{
    public IReadOnlyList<SubmitParentCandidate> Candidates { get; init; } = Candidates ?? [];
}

/// <summary>
/// Read-only lookups the caller already ran, as evidence for <see cref="SubmitProposedParentResolver.Propose"/>.
/// The owner members come from <see cref="IEpisodeUrlRouter.RouteByOwner"/>; the by-name lists come from
/// <see cref="PodcastNameAttachLookup"/> / <see cref="PublisherNameAttachLookup"/> queried with
/// <see cref="SubmitProposedParentResolver.DraftName"/> for the guessed kind. Scraped fields come from the
/// resolved streaming item; <see cref="OwnerTitle"/> is the platform show / channel title.
/// </summary>
public sealed record SubmitParentEvidence(
    Podcast? OwnerPodcast = null,
    CatalogueParentMatch? OwnerParent = null,
    IReadOnlyList<Podcast>? PodcastsByName = null,
    IReadOnlyList<TvShow>? TvShowsByName = null,
    IReadOnlyList<NewsOrganisation>? NewsOrganisationsByName = null,
    string? ScrapedShowName = null,
    string? Publisher = null,
    StreamingService? StreamingService = null,
    string? OwnerTitle = null);

/// <summary>
/// Proposes the parent for a staged item from the guessed kind and the lookups already run: the owner match of
/// the same kind wins, then one name match, then several (Ambiguous), else a new draft named the way today's
/// submit would name it (<see cref="NonPodcastShowNameResolver"/> for a TV show, show name then publisher for a
/// news organisation). A film has no parent, and a rejected URL gets none. Pure: no lookups, no writes; nothing
/// reads this yet.
/// </summary>
public static class SubmitProposedParentResolver
{
    public static SubmitProposedParent? Propose(SubmitGuess guess, SubmitParentEvidence evidence)
    {
        ArgumentNullException.ThrowIfNull(guess);
        ArgumentNullException.ThrowIfNull(evidence);
        if (guess.Reject)
        {
            return null;
        }

        return guess.ContentKind switch
        {
            SubmitClassification.Episode => ProposePodcast(evidence),
            SubmitClassification.TvShowEpisode => ProposeTvShow(evidence),
            SubmitClassification.NewsReport => ProposeNewsParent(evidence),
            _ => null
        };
    }

    /// <summary>
    /// The name a new parent of <paramref name="kind"/> would get, and the name to query existing parents by.
    /// Null when nothing usable was scraped or resolved.
    /// </summary>
    public static string? DraftName(SubmitProposedParentKind kind, SubmitParentEvidence evidence)
    {
        ArgumentNullException.ThrowIfNull(evidence);
        var name = kind switch
        {
            SubmitProposedParentKind.Podcast => FirstNonEmpty(evidence.OwnerTitle, evidence.ScrapedShowName),
            SubmitProposedParentKind.TvShow => FirstNonEmpty(
                NonPodcastShowNameResolver.TrySeriesName(evidence.ScrapedShowName, evidence.Publisher, evidence.StreamingService),
                evidence.OwnerTitle),
            _ => FirstNonEmpty(evidence.ScrapedShowName, evidence.Publisher, evidence.OwnerTitle)
        };
        return name?.Trim();
    }

    private static SubmitProposedParent ProposePodcast(SubmitParentEvidence evidence) =>
        evidence.OwnerPodcast is { } owner
            ? Existing(SubmitProposedParentKind.Podcast, owner)
            : FromNameMatches(SubmitProposedParentKind.Podcast, evidence.PodcastsByName, evidence);

    private static SubmitProposedParent ProposeTvShow(SubmitParentEvidence evidence) =>
        evidence.OwnerParent is { Kind: CatalogueParentKind.TvShow } owner
            ? Existing(SubmitProposedParentKind.TvShow, owner.Parent)
            : FromNameMatches(SubmitProposedParentKind.TvShow, evidence.TvShowsByName, evidence);

    private static SubmitProposedParent ProposeNewsParent(SubmitParentEvidence evidence) =>
        evidence.OwnerParent switch
        {
            { Kind: CatalogueParentKind.NewsOrganisation } owner => Existing(SubmitProposedParentKind.NewsOrganisation, owner.Parent),
            { Kind: CatalogueParentKind.NewsShow } owner => Existing(SubmitProposedParentKind.NewsShow, owner.Parent),
            _ => FromNameMatches(SubmitProposedParentKind.NewsOrganisation, evidence.NewsOrganisationsByName, evidence)
        };

    private static SubmitProposedParent FromNameMatches<T>(
        SubmitProposedParentKind kind,
        IReadOnlyList<T>? matches,
        SubmitParentEvidence evidence)
        where T : Publisher =>
        matches switch
        {
            { Count: 1 } => Existing(kind, matches[0]),
            { Count: > 1 } => new SubmitProposedParent(
                SubmitProposedParentMode.Ambiguous,
                kind,
                Candidates: matches.Select(SubmitParentCandidate.Of).ToArray()),
            _ => new SubmitProposedParent(SubmitProposedParentMode.New, kind, DraftName: DraftName(kind, evidence))
        };

    private static SubmitProposedParent Existing(SubmitProposedParentKind kind, Publisher parent) =>
        new(SubmitProposedParentMode.Existing, kind, Existing: SubmitParentCandidate.Of(parent));

    private static string? FirstNonEmpty(params string?[] values) =>
        values.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value));
}
