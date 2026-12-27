using RedditPodcastPoster.Catalogue.Authority;
using RedditPodcastPoster.Models.Catalogue;
using RedditPodcastPoster.Models.Cosmos;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.News;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.Models.TvShows;

namespace RedditPodcastPoster.UrlSubmission.Planning;

/// <summary>
/// The catalogue writes one submit would make, in the order it makes them (#1211 / #1681, proposal §3.5). Built by
/// <c>CategorisedItemProcessor</c>, <c>CatalogueKindSubmitter</c> and <c>CatalogueParentSubmitter</c> once every
/// gate, match and enrichment has run; applied by <see cref="SubmitPlanCommitter"/>. Today's immediate submit builds
/// and commits in one call. With <c>SubmitOptions.PlanOnly</c> the plan is returned on the result instead and
/// nothing is written. Every entity already carries its id, so committing the same plan again upserts the same
/// documents (no duplicates); a new parent's file key is allocated only at commit.
/// </summary>
public sealed record SubmitPlan(IReadOnlyList<SubmitPlanWrite> Writes)
{
    public static SubmitPlan Of(params SubmitPlanWrite?[] writes) =>
        new(writes.OfType<SubmitPlanWrite>().ToArray());

    public bool IsEmpty => Writes.Count == 0;
}

/// <summary>One write in a <see cref="SubmitPlan"/>.</summary>
public abstract record SubmitPlanWrite;

/// <summary>
/// Save a new film, TV show or news organisation. Commit first allocates (and claims) its file key from
/// <paramref name="FileKeyName"/> (the name at the point today's submit allocated it) and the entity's id, so planning
/// never claims a key. The allocator returns the same key to a same-id retry, so a re-commit does not re-key.
/// </summary>
public sealed record SubmitPlanCreatePublisher(Publisher Publisher, FileKeyKind FileKeyKind, string FileKeyName)
    : SubmitPlanWrite;

/// <summary>
/// Fill missing identity ids on an existing TV show, on a freshly read copy (ETag-guarded, RPP #1412), so a trailer
/// attached since this request read the show is not dropped by a full-document upsert.
/// </summary>
public sealed record SubmitPlanApplyTvShowIdentity(Guid TvShowId, CatalogueAuthorityIds? Ids) : SubmitPlanWrite;

/// <summary>Upsert a podcast (new, or enriched by this submit).</summary>
public sealed record SubmitPlanSavePodcast(Podcast Podcast) : SubmitPlanWrite;

/// <summary>Upsert a podcast episode (new, enriched, or a #1416 split-off).</summary>
public sealed record SubmitPlanSaveEpisode(Episode Episode) : SubmitPlanWrite;

/// <summary>Upsert a news report or TV episode.</summary>
public sealed record SubmitPlanSavePlayable(Playable Playable) : SubmitPlanWrite;
