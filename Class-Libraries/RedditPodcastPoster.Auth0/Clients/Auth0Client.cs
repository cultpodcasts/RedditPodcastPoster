using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RedditPodcastPoster.Auth0.Configuration;
using RedditPodcastPoster.Auth0.Models;

namespace RedditPodcastPoster.Auth0.Clients;

public class Auth0Client(
    IOptions<Auth0Options> auth0Options,
    HttpClient httpClient,
    IAuth0ClientTokenCache tokenCache,
#pragma warning disable CS9113 // Parameter is unread.
    ILogger<Auth0Client> logger
#pragma warning restore CS9113 // Parameter is unread.
)
    : IAuth0Client
{
    private readonly Auth0Options _auth0Options = auth0Options.Value;

    public Task<string> GetClientToken() => tokenCache.GetOrMint(CacheKey, MintToken);

    public void InvalidateClientToken(string rejectedToken) => tokenCache.Invalidate(CacheKey, rejectedToken);

    private string CacheKey => $"{_auth0Options.Domain}|{_auth0Options.Audience}|{_auth0Options.ClientId}";

    private async Task<MintedAuth0Token> MintToken()
    {
        var auth0ApiTokenRequest = new Auth0ApiTokenRequest
        {
            ClientId = _auth0Options.ClientId,
            ClientSecret = _auth0Options.ClientSecret,
            Audience = _auth0Options.Audience,
            GrantType = "client_credentials"
        };

        var json = JsonSerializer.Serialize(auth0ApiTokenRequest);
        var httpContent = new StringContent(json, MediaTypeHeaderValue.Parse("application/json"));
        var auth0TokenResponse =
            await httpClient.PostAsync($"https://{_auth0Options.Domain}/oauth/token", httpContent);
        auth0TokenResponse.EnsureSuccessStatusCode();
        await using var contentStream = await auth0TokenResponse.Content.ReadAsStreamAsync();
        var auth0ApiToken = await JsonSerializer.DeserializeAsync<Auth0ApiToken>(contentStream);
        return new MintedAuth0Token(auth0ApiToken!.AccessToken, auth0ApiToken.ExpiresIn);
    }
}
