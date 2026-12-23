using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using RedditPodcastPoster.Models.Search;
using RedditPodcastPoster.Persistence.Abstractions.Repositories;

namespace RedditPodcastPoster.EntitySearchIndexer.D1Search;

public interface ID1SearchTokenSource
{
    /// <summary>
    /// An Auth0 client_credentials token for the writer, reused (in this process and, through the shared store, by
    /// other processes) until five minutes before it expires.
    /// </summary>
    Task<string> GetToken(CancellationToken cancellationToken);

    /// <summary>
    /// Drops the cached token and does not take it from the shared store again (after a 401: rotated secret or a
    /// rebuilt client).
    /// </summary>
    void Invalidate();
}

/// <summary>
/// The Auth0 M2M token of the D1 search writer, cached in memory (singleton) and in a shared store
/// (<see cref="ID1SearchWriterTokenStore"/>, #1918). Auth0 meters M2M token issues, and a token lasts a day by
/// default, so one token serves every process and write until shortly before it expires. The store is only an
/// optimisation: without it, or when it fails, a token is requested from Auth0. The secret is sent only to the
/// configured Auth0 domain; neither it nor the token is ever logged.
/// </summary>
public sealed class D1SearchTokenSource(
    IHttpClientFactory httpClientFactory,
    D1SearchConnection connection,
    TimeProvider timeProvider,
    ILogger<D1SearchTokenSource> logger,
    ID1SearchWriterTokenStore? store = null) : ID1SearchTokenSource
{
    public const string HttpClientName = "d1-search-auth0";
    private static readonly TimeSpan RefreshBeforeExpiry = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan StoreTimeout = TimeSpan.FromSeconds(10);
    private readonly D1SearchConnection _connection = connection;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private volatile CachedToken? _token;
    private volatile string? _rejected;

    public async Task<string> GetToken(CancellationToken cancellationToken)
    {
        if (TryFresh(out var token))
        {
            return token;
        }

        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (TryFresh(out token))
            {
                return token;
            }

            if (await ReadShared(cancellationToken) is { } shared)
            {
                _token = shared;
                return shared.Token;
            }

            var client = httpClientFactory.CreateClient(HttpClientName);
            using var response = await client.PostAsJsonAsync(
                new Uri($"https://{_connection.Auth0Domain}/oauth/token"),
                new TokenRequest(_connection.ClientId, _connection.ClientSecret, _connection.Audience),
                cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                // Auth0's error body names the problem (access_denied, invalid client); it never echoes the secret.
                var body = await response.Content.ReadAsStringAsync(cancellationToken);
                throw new D1SearchWriteException(
                    $"Auth0 token request for the D1 search writer failed with {(int)response.StatusCode}: {Truncate(body)}");
            }

            var issued = await response.Content.ReadFromJsonAsync<TokenResponse>(cancellationToken)
                         ?? throw new D1SearchWriteException("Auth0 returned no token for the D1 search writer.");
            if (string.IsNullOrWhiteSpace(issued.AccessToken))
            {
                throw new D1SearchWriteException("Auth0 returned an empty token for the D1 search writer.");
            }

            var expires = timeProvider.GetUtcNow().AddSeconds(Math.Max(0, issued.ExpiresIn));
            _token = new CachedToken(issued.AccessToken, expires);
            // Warning, not Information: production filters RedditPodcastPoster to Warning, and these lines (about one a
            // day) are how Auth0's metered issues are counted (#1918).
            logger.LogWarning(
                "D1 search writer: Auth0 issued a new token, expiring {ExpiresUtc:O}.", expires);
            await SaveShared(issued.AccessToken, expires, cancellationToken);
            return issued.AccessToken;
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Invalidate()
    {
        if (_token is { } cached)
        {
            _rejected = cached.Token;
        }

        _token = null;
    }

    private async Task<CachedToken?> ReadShared(CancellationToken cancellationToken)
    {
        if (store is null)
        {
            return null;
        }

        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(StoreTimeout);
            var stored = await store.GetAsync(timeout.Token);
            if (stored is null || string.IsNullOrWhiteSpace(stored.AccessToken) ||
                stored.IssuedFor != IssuedFor() || stored.AccessToken == _rejected ||
                !IsFresh(stored.ExpiresUtc))
            {
                return null;
            }

            return new CachedToken(stored.AccessToken, stored.ExpiresUtc);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            // Only the exception type: a serializer or Cosmos message could quote the document.
            logger.LogWarning(
                "D1 search writer: could not read the shared token ({ExceptionType}); requesting one from Auth0.",
                ex.GetType().Name);
            return null;
        }
    }

    private async Task SaveShared(string accessToken, DateTimeOffset expires, CancellationToken cancellationToken)
    {
        if (store is null || !IsFresh(expires))
        {
            return;
        }

        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(StoreTimeout);
            await store.SaveAsync(
                new D1SearchWriterToken
                {
                    AccessToken = accessToken,
                    ExpiresUtc = expires,
                    IssuedFor = IssuedFor(),
                    TimeToLiveSeconds = (int)Math.Min(int.MaxValue, (expires - timeProvider.GetUtcNow()).TotalSeconds)
                },
                timeout.Token);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(
                "D1 search writer: could not save the shared token ({ExceptionType}); other processes will request their own.",
                ex.GetType().Name);
        }
    }

    private string IssuedFor() => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
        $"{_connection.Auth0Domain}\n{_connection.ClientId}\n{_connection.Audience}")));

    private bool IsFresh(DateTimeOffset expires) => expires - RefreshBeforeExpiry > timeProvider.GetUtcNow();

    private bool TryFresh(out string token)
    {
        if (_token is { } cached && IsFresh(cached.ExpiresAt))
        {
            token = cached.Token;
            return true;
        }

        token = string.Empty;
        return false;
    }

    private static string Truncate(string body) => body.Length <= 300 ? body : body[..300] + "…";

    private sealed record CachedToken(string Token, DateTimeOffset ExpiresAt);

    private sealed record TokenRequest(
        [property: JsonPropertyName("client_id")] string ClientId,
        [property: JsonPropertyName("client_secret")] string ClientSecret,
        [property: JsonPropertyName("audience")] string Audience)
    {
        [JsonPropertyName("grant_type")] public string GrantType => "client_credentials";
    }

    private sealed record TokenResponse(
        [property: JsonPropertyName("access_token")] string? AccessToken,
        [property: JsonPropertyName("expires_in")] long ExpiresIn);
}

/// <summary>A D1 search write that could not be completed; always caught and logged by <see cref="D1SearchIndexWriter"/>.</summary>
public sealed class D1SearchWriteException(string message) : Exception(message);
