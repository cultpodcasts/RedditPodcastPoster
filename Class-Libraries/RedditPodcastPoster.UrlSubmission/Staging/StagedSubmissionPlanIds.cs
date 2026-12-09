using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Models.Films;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.News;
using RedditPodcastPoster.Models.StagedSubmissions;
using RedditPodcastPoster.Models.TvShows;
using RedditPodcastPoster.UrlSubmission.Planning;

namespace RedditPodcastPoster.UrlSubmission.Staging;

/// <summary>
/// Rewrites a submit plan's ids onto the ids a staged commit pre-allocated (S7), so a retry upserts the same
/// documents, and applies the curator's title and description edits to the child in the same write.
/// <para>
/// Only the new child and, when the commit created it, the new parent are rewritten. A new podcast parent is saved
/// with <c>IndexAllEpisodes</c> off: a parent created by steering never gets index-all-episodes.
/// </para>
/// </summary>
internal static class StagedSubmissionPlanIds
{
    public static SubmitPlan Apply(SubmitPlan plan, StagedCommitWriteRequest request)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(request);
        var writes = plan.Writes.Select(write => Rewrite(write, request)).ToArray();
        return new SubmitPlan(writes);
    }

    private static SubmitPlanWrite Rewrite(SubmitPlanWrite write, StagedCommitWriteRequest request)
    {
        var parentId = request.ParentId;
        var decision = request.Decision;
        switch (write)
        {
            case SubmitPlanCreatePublisher { Publisher: Film film }:
                film.Id = request.ChildId;
                ApplyEdits(film, decision);
                return write;

            case SubmitPlanSavePodcast { Podcast: var podcast } when request.NewParent && parentId is { } podcastParent:
                podcast.Id = podcastParent;
                podcast.IndexAllEpisodes = false;
                return write;

            case SubmitPlanSaveEpisode { Episode: var episode }:
                episode.Id = request.ChildId;
                if (parentId is { } episodeParent)
                {
                    episode.PodcastId = episodeParent;
                }

                ApplyEdits(episode, decision);
                return write;

            case SubmitPlanSavePlayable { Playable: NewsReport report }:
                report.Id = request.ChildId;
                if (parentId is { } reportParent)
                {
                    if (decision.ParentKind == StagedSubmissionParentKind.NewsShow)
                    {
                        report.NewsShowId = reportParent;
                    }
                    else
                    {
                        report.NewsOrganisationId = reportParent;
                    }
                }

                ApplyEdits(report, decision);
                return write;

            case SubmitPlanSavePlayable { Playable: TvShowEpisode tvShowEpisode }:
                tvShowEpisode.Id = request.ChildId;
                if (parentId is { } tvShowParent)
                {
                    tvShowEpisode.TvShowId = tvShowParent;
                }

                ApplyEdits(tvShowEpisode, decision);
                return write;

            default:
                return write;
        }
    }

    private static void ApplyEdits(Playable playable, StagedSubmissionDecision decision)
    {
        if (!string.IsNullOrWhiteSpace(decision.Title))
        {
            playable.Title = decision.Title.Trim();
        }

        if (!string.IsNullOrWhiteSpace(decision.Description))
        {
            playable.Description = decision.Description.Trim();
        }
    }

    private static void ApplyEdits(Film film, StagedSubmissionDecision decision)
    {
        // A film's title is its publisher name.
        if (!string.IsNullOrWhiteSpace(decision.Title))
        {
            film.Name = decision.Title.Trim();
        }

        if (!string.IsNullOrWhiteSpace(decision.Description))
        {
            film.Description = decision.Description.Trim();
        }
    }
}
