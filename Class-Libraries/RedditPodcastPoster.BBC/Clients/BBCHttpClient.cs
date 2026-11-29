using System.Net;
using Microsoft.Extensions.Logging;

namespace RedditPodcastPoster.BBC.Clients;

public class BBCHttpClient(
    HttpClient httpClient,
    ILogger<BBCHttpClient> logger) : IBBCHttpClient
{
    public Task<HttpResponseMessage> GetAsync(Uri url) =>
        GetAsync(url, treatNotFoundAsExpected: false);

    public Task<HttpResponseMessage> GetAllowingNotFoundAsync(Uri url) =>
        GetAsync(url, treatNotFoundAsExpected: true);

    private async Task<HttpResponseMessage> GetAsync(Uri url, bool treatNotFoundAsExpected)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url.PathAndQuery);
        request.Headers.Host = url.Host;
        var response = await httpClient.GetAsync(url);
        if (response.StatusCode == HttpStatusCode.OK)
        {
            logger.LogInformation("bbc-http-client get: '{url}', status: {status}.", url, response.StatusCode);
        }
        else if (treatNotFoundAsExpected && response.StatusCode == HttpStatusCode.NotFound)
        {
            // Expected miss (optional feed). Caller owns the skip Warning — do not LogError.
        }
        else
        {
            logger.LogError("bbc-http-client failure. get: '{url}', status: {status}.", url, response.StatusCode);
        }

        return response;
    }
}