using Microsoft.Extensions.Logging;
using RedditPodcastPoster.HboMax.Episodes;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;

namespace TvShowEpisodeLinks;

/// <summary>
/// Attaches HBO Max watch links to a TV show's stored episodes (RPP #1811). A dry run unless <c>--apply</c>.
/// </summary>
public class Processor(
    ITvShowRepository tvShows,
    IHboMaxEpisodeLinkResolver resolver,
    ILogger<Processor> logger)
{
    public async Task<int> Process(TvShowEpisodeLinksRequest request, CancellationToken cancellationToken)
    {
        var show = await tvShows.GetTvShow(request.TvShowId);
        if (show is null)
        {
            logger.LogError("TV show '{id}' was not found.", request.TvShowId);
            return 1;
        }

        var plan = await resolver.Plan(show, cancellationToken);
        Console.WriteLine($"{show.Name} ({show.Id}) status={plan.Status} {plan.Detail}");
        if (plan.Status != HboMaxLinkPlanStatus.Planned)
        {
            return plan.Status == HboMaxLinkPlanStatus.PageUnreadable ? 2 : 1;
        }

        foreach (var match in plan.Matches)
        {
            Console.WriteLine(
                $"  LINK S{match.Listed.SeasonNumber:00}E{match.Listed.EpisodeNumber:00} '{match.StoredTitle}' " +
                $"({match.EpisodeId}) {match.Listed.Url}");
        }

        foreach (var title in plan.Ambiguous)
        {
            Console.WriteLine($"  AMBIGUOUS '{title}'");
        }

        foreach (var title in plan.UnmatchedStored)
        {
            Console.WriteLine($"  NOT ON THE PAGE '{title}'");
        }

        foreach (var listed in plan.NotStored)
        {
            Console.WriteLine($"  NOT STORED S{listed.SeasonNumber:00}E{listed.EpisodeNumber:00} '{listed.Title}'");
        }

        if (plan.IncompleteSeasons.Count > 0)
        {
            Console.WriteLine(
                $"  WARNING: not every episode could be read for season(s) {string.Join(", ", plan.IncompleteSeasons)}.");
        }

        Console.WriteLine($"  matched={plan.Matches.Count} alreadyLinked={plan.AlreadyLinked}");
        if (!request.Apply)
        {
            Console.WriteLine("Dry run: nothing written. Add --apply to write the links.");
            return 0;
        }

        var result = await resolver.Apply(plan, cancellationToken);
        if (result.Refused is not null)
        {
            Console.WriteLine($"Nothing written: {result.Refused} Run again when the pages can be read.");
            return 2;
        }

        Console.WriteLine($"  linked={result.Linked} skipped={result.Skipped} failed={result.Failed}");
        return result.Failed > 0 ? 2 : 0;
    }
}
