using RedditPodcastPoster.AbcListen.Matching;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.PodcastServices.Abstractions.Streaming;

namespace RedditPodcastPoster.AbcListen;

public static class AbcListenStreamingService
{
    public static readonly StreamingService Service = StreamingService.AbcListen;

    // The host is shared with the rest of abc.net.au, so the key is resolved from the path. There is no compact
    // payload: search carries the full link, which clients already expand without a per-service rule.
    public static readonly IStreamingServiceRegistration Registration = new StreamingServiceRegistration(
        Service,
        tryResolve: url => AbcListenUrlMatcher.IsSubmitUrl(url) ? StreamingServiceWire.ToKey(Service) : null);
}
