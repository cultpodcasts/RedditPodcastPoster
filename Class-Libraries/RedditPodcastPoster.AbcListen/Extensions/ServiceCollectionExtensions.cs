using Microsoft.Extensions.DependencyInjection;
using RedditPodcastPoster.AbcListen.Extractors;
using RedditPodcastPoster.AbcListen.Matching;
using RedditPodcastPoster.Models.Podcasts;
using RedditPodcastPoster.OpenGraph.Extensions;
using RedditPodcastPoster.PodcastServices.Abstractions.Categorisers;
using RedditPodcastPoster.PodcastServices.Abstractions.Streaming;

namespace RedditPodcastPoster.AbcListen.Extensions;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddAbcListenServices(this IServiceCollection services)
    {
        services.AddHttpClient(nameof(AbcListenPageMetaDataExtractor), client =>
        {
            client.DefaultRequestHeaders.UserAgent.ParseAdd(
                "Mozilla/5.0 (Windows NT 10.0; Win64; x64; rv:135.0) Gecko/20100101 Firefox/135.0");
            client.DefaultRequestHeaders.Accept.ParseAdd("text/html");
        });

        return services
            .AddOpenGraphExtractor()
            .AddScoped<IAbcListenPageMetaDataExtractor, AbcListenPageMetaDataExtractor>()
            .AddScoped<INonPodcastServiceAdapter>(provider =>
                new CatalogKeyedNonPodcastServiceAdapter(
                    StreamingService.AbcListen,
                    AbcListenUrlMatcher.IsSubmitUrl,
                    AbcListenUrlMatcher.IsSubmitUrl,
                    url => provider.GetRequiredService<IAbcListenPageMetaDataExtractor>().GetMetaData(url),
                    (url, html) => provider.GetRequiredService<IAbcListenPageMetaDataExtractor>().ExtractFromHtml(url, html),
                    AbcListenUrlMatcher.Canonicalize));
    }
}