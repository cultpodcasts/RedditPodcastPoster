using RedditPodcastPoster.Models.Podcasts;

namespace RedditPodcastPoster.Persistence.Abstractions.Repositories;

/// <summary>
/// The write path of a move between the <c>Podcasts</c> and <c>NewsPodcasts</c> containers (ADR 0008). The move must
/// write the destination row while the source row still exists, which a plain save refuses. Only the transfer calls
/// this.
/// </summary>
public interface IParentKindTransferWriter<in TParent> where TParent : PodcastBase
{
    /// <summary>
    /// Saves <paramref name="parent"/> even though its id is still in the other container. Refused
    /// (<see cref="ParentKindTransferNotHeldException"/>) unless <paramref name="handle"/> still holds the transfer
    /// lock for this id and its job is running, both for a <c>NewsPodcast</c> move.
    /// </summary>
    Task SaveForTransfer(TParent parent, ParentKindTransferLockHandle handle);
}
