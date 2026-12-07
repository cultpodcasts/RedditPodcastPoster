using RedditPodcastPoster.Catalogue.Authority;
using RedditPodcastPoster.Models.Films;
using RedditPodcastPoster.Models.News;
using RedditPodcastPoster.Models.TvShows;
using RedditPodcastPoster.Persistence.Abstractions.FileKeys;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;

namespace RedditPodcastPoster.UrlSubmission.Planning;

/// <summary>
/// Applies a <see cref="SubmitPlan"/> in order with the same repository calls today's submit made inline. Each
/// processor builds one from the stores it already holds, so the immediate path writes through exactly the same
/// repository instances (and existing tests observe exactly the same saves). A write whose store the processor does
/// not hold is a programming error and throws before anything is written.
/// <para>
/// Idempotent: entities are upserted by their own id, and a re-commit calls <see cref="IFileKeyAllocator.Allocate"/>
/// again; the allocator returns the key this id already holds (no <c>_2</c> suffix, no re-key).
/// </para>
/// </summary>
public sealed class SubmitPlanCommitter(
    IPodcastRepository? podcasts = null,
    IEpisodeRepository? episodes = null,
    IFilmRepository? films = null,
    ITvShowRepository? tvShows = null,
    ITvShowEpisodeRepository? tvShowEpisodes = null,
    INewsOrganisationRepository? newsOrganisations = null,
    INewsReportRepository? newsReports = null,
    IFileKeyAllocator? fileKeyAllocator = null,
    ICatalogueIdentityEnricher? identityEnricher = null)
{
    public async Task Commit(SubmitPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        foreach (var write in plan.Writes)
        {
            EnsureStore(write);
        }

        foreach (var write in plan.Writes)
        {
            await Apply(write);
        }
    }

    private async Task Apply(SubmitPlanWrite write)
    {
        switch (write)
        {
            case SubmitPlanCreatePublisher create:
                // Always allocate, as the immediate submit did: a new publisher carries only a provisional key from
                // its constructor. The allocator keeps the key a same-id retry already claimed, so re-committing the
                // plan gets the same key back.
                create.Publisher.FileKey = await fileKeyAllocator!.Allocate(
                    create.FileKeyKind, create.FileKeyName, create.Publisher.Id);

                switch (create.Publisher)
                {
                    case Film film:
                        await films!.Save(film);
                        break;
                    case TvShow show:
                        await tvShows!.Save(show);
                        break;
                    case NewsOrganisation organisation:
                        await newsOrganisations!.Save(organisation);
                        break;
                }

                break;
            case SubmitPlanApplyTvShowIdentity identity:
                var ids = identity.Ids;
                await tvShows!.Update(identity.TvShowId, latest => identityEnricher!.ApplyMissing(latest, ids));
                break;
            case SubmitPlanSavePodcast podcast:
                await podcasts!.Save(podcast.Podcast);
                break;
            case SubmitPlanSaveEpisode episode:
                await episodes!.Save(episode.Episode);
                break;
            case SubmitPlanSavePlayable { Playable: NewsReport report }:
                await newsReports!.Save(report);
                break;
            case SubmitPlanSavePlayable { Playable: TvShowEpisode tvShowEpisode }:
                await tvShowEpisodes!.Save(tvShowEpisode);
                break;
        }
    }

    private void EnsureStore(SubmitPlanWrite write)
    {
        var missing = write switch
        {
            SubmitPlanCreatePublisher create => fileKeyAllocator is null || create.Publisher switch
            {
                Film => films is null,
                TvShow => tvShows is null,
                NewsOrganisation => newsOrganisations is null,
                _ => true
            },
            SubmitPlanApplyTvShowIdentity => tvShows is null || identityEnricher is null,
            SubmitPlanSavePodcast => podcasts is null,
            SubmitPlanSaveEpisode => episodes is null,
            SubmitPlanSavePlayable { Playable: NewsReport } => newsReports is null,
            SubmitPlanSavePlayable { Playable: TvShowEpisode } => tvShowEpisodes is null,
            _ => true
        };
        if (missing)
        {
            throw new InvalidOperationException(
                $"This committer cannot apply a {write.GetType().Name} ({Describe(write)}).");
        }
    }

    private static string Describe(SubmitPlanWrite write) => write switch
    {
        SubmitPlanCreatePublisher create => create.Publisher.GetType().Name,
        SubmitPlanSavePlayable save => save.Playable.GetType().Name,
        _ => write.GetType().Name
    };
}
