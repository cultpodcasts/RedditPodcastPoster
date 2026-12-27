using System.Linq.Expressions;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;

namespace Api.Services.Podcasts;

/// <summary>
/// Detects whether any episode under a podcast already carries a BBC Sounds (or legacy bbc) link,
/// so curator UI can gate brand-PID URL lookup (website #734).
/// </summary>
public static class PodcastBbcSoundsEvidence
{
    /// <summary>
    /// Cosmos-translatable predicates (one key each). Member access so in-memory fakes rewrite
    /// missing keys as Cosmos undefined instead of throwing. Queried separately so a missing
    /// <c>bbcSounds</c> key cannot disturb the legacy <c>bbc</c> check (and vice versa).
    /// </summary>
    public static Expression<Func<Episode, bool>> HasBbcSoundsLink { get; } =
        episode => episode.Services != null && episode.Services["bbcSounds"].Url != null;

    public static Expression<Func<Episode, bool>> HasLegacyBbcLink { get; } =
        episode => episode.Services != null && episode.Services["bbc"].Url != null;

    public static async Task<bool> AnyEpisodeAsync(
        IEpisodeRepository episodeRepository,
        Guid podcastId,
        CancellationToken cancellationToken = default)
    {
        if (await AnyMatchingAsync(episodeRepository, podcastId, HasBbcSoundsLink, cancellationToken))
        {
            return true;
        }

        return await AnyMatchingAsync(episodeRepository, podcastId, HasLegacyBbcLink, cancellationToken);
    }

    private static async Task<bool> AnyMatchingAsync(
        IEpisodeRepository episodeRepository,
        Guid podcastId,
        Expression<Func<Episode, bool>> selector,
        CancellationToken cancellationToken)
    {
        await foreach (var _ in episodeRepository
                           .GetByPodcastId(podcastId, selector)
                           .WithCancellation(cancellationToken))
        {
            return true;
        }

        return false;
    }
}
