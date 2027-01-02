using System.Linq.Expressions;
using RedditPodcastPoster.Models.Episodes;
using RedditPodcastPoster.Models.News;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;

namespace RedditPodcastPoster.Persistence.Repositories;

/// <summary>
/// <see cref="IAllPodcastRepository"/> over the two per-kind repositories, which already return one row per id while
/// a transfer is open. Podcasts are always read first, then news podcasts.
/// </summary>
public class AllPodcastRepository(
    IPodcastRepository podcasts,
    INewsPodcastRepository newsPodcasts) : IAllPodcastRepository
{
    public async Task<PodcastBase?> GetPodcast(Guid podcastId) =>
        (PodcastBase?) await podcasts.GetPodcast(podcastId) ?? await newsPodcasts.GetNewsPodcast(podcastId);

    public async Task<PodcastBase?> GetParent(Episode episode)
    {
        ArgumentNullException.ThrowIfNull(episode);
        return episode.NewsOrganisationId is null
            ? await GetPodcast(episode.PodcastId)
            : await newsPodcasts.GetNewsPodcast(episode.PodcastId);
    }

    public Task Save(PodcastBase entity) =>
        entity switch
        {
            Podcast podcast => podcasts.Save(podcast),
            NewsPodcast newsPodcast => newsPodcasts.Save(newsPodcast),
            _ => throw new ArgumentException(
                $"'{entity.GetType().Name}' is not a stored podcast kind.", nameof(entity))
        };

    public async Task<int> Count() => await podcasts.Count() + await newsPodcasts.Count();

    public async IAsyncEnumerable<PodcastBase> GetAll()
    {
        // A transfer verified between the two reads would list its id in both, so the second copy is dropped.
        var seen = new HashSet<Guid>();
        await foreach (var podcast in podcasts.GetAll())
        {
            seen.Add(podcast.Id);
            yield return podcast;
        }

        await foreach (var newsPodcast in newsPodcasts.GetAll())
        {
            if (seen.Add(newsPodcast.Id))
            {
                yield return newsPodcast;
            }
        }
    }

    public async Task<PodcastBase?> GetBy(Expression<Func<PodcastBase, bool>> selector) =>
        (PodcastBase?) await podcasts.GetBy(For<Podcast, bool>(selector)) ??
        await newsPodcasts.GetBy(For<NewsPodcast, bool>(selector));

    public async IAsyncEnumerable<PodcastBase> GetAllBy(Expression<Func<PodcastBase, bool>> selector)
    {
        var seen = new HashSet<Guid>();
        await foreach (var podcast in podcasts.GetAllBy(For<Podcast, bool>(selector)))
        {
            seen.Add(podcast.Id);
            yield return podcast;
        }

        await foreach (var newsPodcast in newsPodcasts.GetAllBy(For<NewsPodcast, bool>(selector)))
        {
            if (seen.Add(newsPodcast.Id))
            {
                yield return newsPodcast;
            }
        }
    }

    /// <summary>
    /// A projection need not carry the id, so a caller that must not see an id twice removes repeats itself.
    /// </summary>
    public async IAsyncEnumerable<TProjection> GetAllBy<TProjection>(
        Expression<Func<PodcastBase, bool>> selector,
        Expression<Func<PodcastBase, TProjection>> projection)
    {
        await foreach (var item in podcasts.GetAllBy(
                           For<Podcast, bool>(selector), For<Podcast, TProjection>(projection)))
        {
            yield return item;
        }

        await foreach (var item in newsPodcasts.GetAllBy(
                           For<NewsPodcast, bool>(selector), For<NewsPodcast, TProjection>(projection)))
        {
            yield return item;
        }
    }

    /// <summary>The same expression over one kind, so the Cosmos LINQ query is typed to that kind's container.</summary>
    private static Expression<Func<TKind, TResult>> For<TKind, TResult>(
        Expression<Func<PodcastBase, TResult>> expression)
        where TKind : PodcastBase
    {
        var parameter = Expression.Parameter(typeof(TKind), expression.Parameters[0].Name);
        var body = new ParameterReplacer(expression.Parameters[0], parameter).Visit(expression.Body);
        return Expression.Lambda<Func<TKind, TResult>>(body, parameter);
    }

    private sealed class ParameterReplacer(ParameterExpression from, ParameterExpression to) : ExpressionVisitor
    {
        protected override Expression VisitParameter(ParameterExpression node) => node == from ? to : node;
    }
}
