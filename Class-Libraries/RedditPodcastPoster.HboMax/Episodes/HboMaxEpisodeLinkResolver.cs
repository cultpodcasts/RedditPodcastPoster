using System.Text;
using RedditPodcastPoster.Models.Services;
using RedditPodcastPoster.Models.TvShows;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;

namespace RedditPodcastPoster.HboMax.Episodes;

public enum HboMaxLinkPlanStatus
{
    Planned,

    /// <summary>The show is removed, or holds no HBO Max watch link.</summary>
    Skipped,

    PageUnreadable
}

/// <summary>A stored episode with no HBO Max link, and the one listed episode with its title.</summary>
public sealed record HboMaxLinkMatch(Guid EpisodeId, string StoredTitle, HboMaxListedEpisode Listed);

public sealed record HboMaxLinkPlan(
    TvShow Show,
    HboMaxLinkPlanStatus Status,
    string? Detail,
    IReadOnlyList<HboMaxLinkMatch> Matches,
    int AlreadyLinked,
    IReadOnlyList<string> UnmatchedStored,
    IReadOnlyList<string> Ambiguous,
    IReadOnlyList<HboMaxListedEpisode> NotStored,
    IReadOnlyList<int> IncompleteSeasons);

/// <summary><see cref="Refused"/> says why nothing was written.</summary>
public sealed record HboMaxLinkApplyResult(int Linked, int Skipped, int Failed, string? Refused = null);

public interface IHboMaxEpisodeLinkResolver
{
    /// <summary>Reads only: which stored episodes would get which HBO Max link.</summary>
    Task<HboMaxLinkPlan> Plan(TvShow show, CancellationToken cancellationToken);

    /// <summary>
    /// Adds the planned links. An episode that changed, went, or gained a link meanwhile is left alone. Nothing is
    /// written when a season could not be read in full: a title seen once may then not be the only one.
    /// </summary>
    Task<HboMaxLinkApplyResult> Apply(HboMaxLinkPlan plan, CancellationToken cancellationToken);
}

/// <summary>
/// #1811, the service link step of #1673: matches the episodes on a show's HBO Max page to its stored episodes by
/// title and attaches the watch link. It never creates an episode and never replaces a link.
/// </summary>
public sealed class HboMaxEpisodeLinkResolver(
    ITvShowEpisodeRepository episodes,
    IHboMaxShowEpisodeReader reader) : IHboMaxEpisodeLinkResolver
{
    public const string ServiceKey = "hboMax";

    public async Task<HboMaxLinkPlan> Plan(TvShow show, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(show);
        var page = show.Services?.GetValueOrDefault(ServiceKey)?.Url;
        if (show.Removed == true)
        {
            return Empty(show, HboMaxLinkPlanStatus.Skipped, "The show is removed.");
        }

        if (page is null)
        {
            return Empty(show, HboMaxLinkPlanStatus.Skipped, "The show has no HBO Max watch link.");
        }

        var listing = await reader.Read(page, cancellationToken);
        if (listing.Error is not null)
        {
            return Empty(show, HboMaxLinkPlanStatus.PageUnreadable, listing.Error);
        }

        var stored = new List<TvShowEpisode>();
        await foreach (var episode in episodes.GetByTvShowId(show.Id).WithCancellation(cancellationToken))
        {
            if (!episode.Removed)
            {
                stored.Add(episode);
            }
        }

        var listedByTitle = listing.Episodes.ToLookup(x => Normalise(x.Title));
        var matches = new List<HboMaxLinkMatch>();
        var unmatched = new List<string>();
        var ambiguous = new List<string>();
        var alreadyLinked = 0;
        foreach (var group in stored.GroupBy(x => Normalise(x.Title)))
        {
            var candidates = group.Key.Length == 0 ? [] : listedByTitle[group.Key].ToList();
            foreach (var episode in group)
            {
                if (HasLink(episode))
                {
                    alreadyLinked++;
                }
                else if (candidates.Count == 0)
                {
                    unmatched.Add(episode.Title);
                }
                else if (candidates.Count > 1 || group.Count() > 1)
                {
                    ambiguous.Add(episode.Title);
                }
                else
                {
                    matches.Add(new HboMaxLinkMatch(episode.Id, episode.Title, candidates[0]));
                }
            }
        }

        var storedTitles = stored.Select(x => Normalise(x.Title)).ToHashSet(StringComparer.Ordinal);
        var notStored = listing.Episodes.Where(x => !storedTitles.Contains(Normalise(x.Title))).ToList();
        return new HboMaxLinkPlan(
            show, HboMaxLinkPlanStatus.Planned, null,
            matches.OrderBy(x => x.Listed.SeasonNumber).ThenBy(x => x.Listed.EpisodeNumber).ToList(),
            alreadyLinked, unmatched, ambiguous, notStored, listing.IncompleteSeasons);
    }

    public async Task<HboMaxLinkApplyResult> Apply(HboMaxLinkPlan plan, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(plan);
        if (plan.IncompleteSeasons.Count > 0)
        {
            return new HboMaxLinkApplyResult(0, 0, 0,
                $"Not every episode could be read for season(s) {string.Join(", ", plan.IncompleteSeasons)}.");
        }

        int linked = 0, skipped = 0, failed = 0;
        foreach (var match in plan.Matches)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var read = await episodes.GetTvShowEpisodeWithETag(plan.Show.Id, match.EpisodeId);
            if (read is null || read.Item.Removed || HasLink(read.Item))
            {
                skipped++;
                continue;
            }

            var services = ServiceLinkMap.CloneWithoutNulls(read.Item.Services) ??
                           new Dictionary<string, ServiceLink>();
            // The key HasLink reads, so the guard and the write cannot disagree. Resolving a key from the URL would
            // need the streaming catalogue, which this console does not load.
            services[ServiceKey] = new ServiceLink { Url = match.Listed.Url };
            var outcome = await episodes.PatchFields(
                plan.Show.Id,
                match.EpisodeId,
                read.ETag,
                new CataloguePlayableFieldPatch
                {
                    SetServices = true,
                    Services = services,
                    ServicesDefined = read.ServicesDefined
                });
            if (outcome == CataloguePlayablePatchOutcome.Patched)
            {
                linked++;
            }
            else
            {
                failed++;
            }
        }

        return new HboMaxLinkApplyResult(linked, skipped, failed);
    }

    private static bool HasLink(TvShowEpisode episode) =>
        episode.Services?.GetValueOrDefault(ServiceKey)?.Url is not null;

    private static HboMaxLinkPlan Empty(TvShow show, HboMaxLinkPlanStatus status, string detail) =>
        new(show, status, detail, [], 0, [], [], [], []);

    private static string Normalise(string title)
    {
        var builder = new StringBuilder(title.Length);
        foreach (var c in title.Normalize(NormalizationForm.FormKC))
        {
            if (char.IsLetterOrDigit(c))
            {
                builder.Append(char.ToLowerInvariant(c));
            }
        }

        return builder.ToString();
    }
}
