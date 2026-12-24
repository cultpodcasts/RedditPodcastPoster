using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.Extensions.Configuration;

namespace EpisodeLanguageRedetectApply;

public interface ICuratorEpisodeLanguageClient
{
    bool HasToken { get; }

    /// <summary>
    /// Sends only <c>lang</c> to <c>PATCH episode/{podcastId}/{episodeId}</c>. True when accepted (202), false when
    /// refused (4xx). Any other answer throws <see cref="HttpRequestException"/>: the write may still land.
    /// </summary>
    Task<bool> SetLanguage(
        Uri api, Guid podcastId, Guid episodeId, string? language, CancellationToken cancellationToken);
}

/// <summary>
/// The curator route, so search is re-indexed as for any curator edit. The token comes from configuration
/// (<c>curator:token</c>, a user secret), never from an argument, and is never printed.
/// </summary>
public class CuratorEpisodeLanguageClient(HttpClient httpClient, IConfiguration configuration)
    : ICuratorEpisodeLanguageClient
{
    private string? Token => configuration["curator:token"];

    public bool HasToken => !string.IsNullOrWhiteSpace(Token);

    public async Task<bool> SetLanguage(
        Uri api, Guid podcastId, Guid episodeId, string? language, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Patch, new Uri(api, $"episode/{podcastId}/{episodeId}"));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Token);
        // "" is the route's way to say English (stored null).
        request.Content = JsonContent.Create(new Dictionary<string, string> { ["lang"] = language ?? string.Empty });
        using var response = await httpClient.SendAsync(request, cancellationToken);
        if (response.StatusCode == HttpStatusCode.Accepted)
        {
            return true;
        }

        if ((int)response.StatusCode is >= 400 and < 500)
        {
            return false;
        }

        throw new HttpRequestException(
            $"The route answered {(int)response.StatusCode}.", null, response.StatusCode);
    }
}
