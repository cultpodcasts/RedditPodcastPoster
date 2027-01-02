using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;

namespace RedditPodcastPoster.Persistence.Writes;

/// <summary>
/// While a move to <c>NewsPodcasts</c> is unfinished its id can have a row in both containers, and every read must
/// return one of them (ADR 0008): the <c>Podcasts</c> row until the job records the copy as verified, the
/// <c>NewsPodcasts</c> row after.
/// </summary>
internal static class ParentTransferVisibility
{
    public static async Task<bool> HiddenFromPodcasts(IParentKindTransferJobStore jobs, Guid id) =>
        await jobs.Get(id) is { } job && IsUnfinishedMove(job) && job.CopyVerifiedUtc != null;

    public static async Task<bool> HiddenFromNewsPodcasts(IParentKindTransferJobStore jobs, Guid id) =>
        await jobs.Get(id) is { } job && IsUnfinishedMove(job) && job.CopyVerifiedUtc == null;

    public static Task<List<Guid>> HiddenFromPodcasts(IParentKindTransferJobStore jobs) =>
        Hidden(jobs, job => job.CopyVerifiedUtc != null);

    public static Task<List<Guid>> HiddenFromNewsPodcasts(IParentKindTransferJobStore jobs) =>
        Hidden(jobs, job => job.CopyVerifiedUtc == null);

    private static async Task<List<Guid>> Hidden(
        IParentKindTransferJobStore jobs,
        Func<ParentKindTransferJob, bool> hidden)
    {
        var ids = new List<Guid>();
        await foreach (var job in jobs.GetByTargetKind(CatalogueParentKind.NewsPodcast))
        {
            if (IsUnfinishedMove(job) && hidden(job))
            {
                ids.Add(job.PodcastId);
            }
        }

        return ids;
    }

    private static bool IsUnfinishedMove(ParentKindTransferJob job) =>
        job.TargetKind == CatalogueParentKind.NewsPodcast && job.Phase != ParentKindTransferJobPhase.Completed;
}
