using System.Net;
using System.Text.Json;
using Moq;

namespace RedditPodcastPoster.HboMax.Tests.BusinessRules;

/// <summary>Made-up show pages in the shape HBO Max embeds, and a client that serves them.</summary>
internal static class HboMaxShowPageFixtures
{
    public static object Episode(string showPath, int season, int number, string title) => new
    {
        episodeNumber = number,
        seasonNumber = (int?)null,
        title = new { full = title, @short = title },
        episodeUrl = $"{showPath}/s{season}/e{number}-slug/id{number}"
    };

    public static string Page(params (int Number, int Declared, object[] Episodes)[] seasons)
    {
        var data = new
        {
            props = new
            {
                pageProps = new
                {
                    mappedData = new
                    {
                        show = new
                        {
                            seasons = seasons.Select(x => new
                            {
                                seasonNumber = x.Number,
                                numberOfEpisodes = x.Declared,
                                episodes = x.Episodes
                            })
                        }
                    }
                }
            }
        };
        return "<html><script id=\"__NEXT_DATA__\" type=\"application/json\">" +
               JsonSerializer.Serialize(data) + "</script></html>";
    }

    /// <summary><paramref name="answeredFrom"/> stands for the address a followed redirect ended at.</summary>
    public static IHttpClientFactory Factory(
        IReadOnlyDictionary<string, string> pages, List<string> requested, Uri? answeredFrom = null)
    {
        var client = new HttpClient(new PageHandler(pages, requested, answeredFrom));
        return Mock.Of<IHttpClientFactory>(x => x.CreateClient(It.IsAny<string>()) == client);
    }

    private sealed class PageHandler(
        IReadOnlyDictionary<string, string> pages, List<string> requested, Uri? answeredFrom)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var url = request.RequestUri!.ToString();
            requested.Add(url);
            return Task.FromResult(pages.TryGetValue(url, out var page)
                ? new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(page),
                    RequestMessage = new HttpRequestMessage(HttpMethod.Get, answeredFrom ?? request.RequestUri)
                }
                : new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }
}
