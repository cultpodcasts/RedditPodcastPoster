using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Microsoft.Extensions.Logging;
using RedditPodcastPoster.EdgeApi.Clients;

namespace RedditPodcastPoster.EntitySearchIndexer.D1Search;

public interface ID1SearchIndexWriter
{
    /// <summary>The sync is enabled and fully configured. Callers skip building documents when false.</summary>
    bool IsActive { get; }

    /// <summary>
    /// Sends the upserts and deletes to the production D1 search index. <b>Never throws</b> for a D1, network or Auth0 failure:
    /// the outcome is logged and returned, so a D1 problem can never break Azure indexing or a curator request.
    /// Only cancellation of <paramref name="cancellationToken"/> propagates.
    /// </summary>
    Task<D1SearchWriteResult> Write(
        IReadOnlyCollection<D1SearchDocument> upserts,
        IReadOnlyCollection<string> deletes,
        CancellationToken cancellationToken);
}

public interface ID1SearchInventoryReader
{
    /// <summary>
    /// Every <c>{ id, modifiedAt }</c> in the production D1 search index, paged through the api Worker's
    /// <c>GET /search/admin/docs/inventory</c> (Api, SP-2.2). Throws <see cref="D1SearchWriteException"/> or
    /// <see cref="D1SearchHttpException"/> when it can't read the whole inventory: a partial inventory would turn live
    /// documents into "orphans", so the caller must not reconcile on one.
    /// </summary>
    Task<IReadOnlyDictionary<string, long>> ReadInventory(
        CancellationToken cancellationToken,
        IProgress<D1SearchReconcileProgress>? progress = null);
}

/// <summary>
/// Writes to the production D1 search index through the api Worker's <c>POST /search/admin/docs</c> (Api SP-1.4):
/// at most 100 upserts and 1000 deletes per request, each id once, one D1 transaction per request. Writes are
/// idempotent (the Worker's <c>modifiedAt</c> guard), so a failed request is retried once and a failed run is
/// simply repeated by the next drip. Failures are logged at Error with the status and the Worker's
/// message (never the token).
/// </summary>
public sealed partial class D1SearchIndexWriter(
    IHttpClientFactory httpClientFactory,
    ID1SearchTokenSource tokenSource,
    D1SearchConnection connection,
    TimeProvider timeProvider,
    ILogger<D1SearchIndexWriter> logger) : ID1SearchIndexWriter, ID1SearchInventoryReader, ID1SearchRebuildClient
{
    public const string HttpClientName = "d1-search";
    public const int MaxUpsertsPerRequest = 100;
    public const int MaxDeletesPerRequest = 1000;
    private const string Route = "search/admin/docs";
    private const string InventoryRoute = "search/admin/docs/inventory";
    public const int InventoryPageSize = 5000;

    private readonly D1SearchConnection _connection = connection;

    /// <summary>
    /// Every body this writer sends is serialised here, so the #1706 podcast id keys are gated in one place: they are
    /// written only while <see cref="D1SearchConnection.SendPodcastIds"/> is on (default on), and off for a Worker that
    /// does not accept them: a Worker without Api migration 0007 rejects unknown keys.
    /// </summary>
    private readonly JsonSerializerOptions _json = CreateJson(connection);
    private int _loggedUnusable;

    public bool IsActive => _connection.IsActive;

    private static JsonSerializerOptions CreateJson(D1SearchConnection connection)
    {
        var resolver = new DefaultJsonTypeInfoResolver();
        resolver.Modifiers.Add(typeInfo =>
        {
            if (typeInfo.Type != typeof(D1SearchDocument))
            {
                return;
            }

            foreach (var property in typeInfo.Properties)
            {
                if (property.Name is D1SearchDocument.PodcastSpotifyIdKey or D1SearchDocument.PodcastYouTubeIdKey)
                {
                    property.ShouldSerialize = (_, value) => connection.SendPodcastIds && value is not null;
                }
            }
        });
        return new JsonSerializerOptions
        {
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            TypeInfoResolver = resolver
        };
    }

    public async Task<D1SearchWriteResult> Write(
        IReadOnlyCollection<D1SearchDocument> upserts,
        IReadOnlyCollection<string> deletes,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(upserts);
        ArgumentNullException.ThrowIfNull(deletes);
        if (!IsActive)
        {
            LogUnusableOnce();
            return D1SearchWriteResult.Skipped;
        }

        var (upsertList, deleteList) = Normalise(upserts, deletes);
        if (upsertList.Count == 0 && deleteList.Count == 0)
        {
            return D1SearchWriteResult.Skipped;
        }

        return await Send(upsertList, deleteList, cancellationToken);
    }

    public async Task<IReadOnlyDictionary<string, long>> ReadInventory(
        CancellationToken cancellationToken,
        IProgress<D1SearchReconcileProgress>? progress = null)
    {
        if (!IsActive)
        {
            throw new D1SearchWriteException("The D1 search sync is not configured.");
        }

        var inventory = new Dictionary<string, long>(StringComparer.Ordinal);
        string? after = null;
        progress?.Report(new D1SearchReconcileProgress(
            D1SearchReconcilePhase.Inventory, 0, Detail: "authenticating"));
        do
        {
            var query = $"?limit={InventoryPageSize}" + (after is null ? string.Empty : $"&after={Uri.EscapeDataString(after)}");
            var page = await WithRetry(() => SendOnce<InventoryPage>(
                HttpMethod.Get, InventoryRoute + query, null, cancellationToken), cancellationToken);
            foreach (var item in page.Items ?? [])
            {
                inventory[item.Id] = item.ModifiedAt;
            }

            if (page.Next is not null && page.Next == after)
            {
                throw new D1SearchWriteException("The search index inventory did not advance; stopping.");
            }

            after = page.Next;
            progress?.Report(new D1SearchReconcileProgress(D1SearchReconcilePhase.Inventory, inventory.Count));
        } while (after is not null);

        progress?.Report(new D1SearchReconcileProgress(
            D1SearchReconcilePhase.Inventory, inventory.Count, inventory.Count));
        logger.LogInformation("D1 search inventory: {Count} document(s).", inventory.Count);
        return inventory;
    }

    private async Task<D1SearchWriteResult> Send(
        IReadOnlyList<D1SearchDocument> upserts,
        IReadOnlyList<string> deletes,
        CancellationToken cancellationToken)
    {
        int upserted = 0, deleted = 0, stale = 0, notFound = 0;
        var requests = Math.Max(
            (upserts.Count + MaxUpsertsPerRequest - 1) / MaxUpsertsPerRequest,
            (deletes.Count + MaxDeletesPerRequest - 1) / MaxDeletesPerRequest);
        for (var i = 0; i < requests; i++)
        {
            var body = new AdminDocsRequest(
                upserts.Skip(i * MaxUpsertsPerRequest).Take(MaxUpsertsPerRequest).ToArray(),
                deletes.Skip(i * MaxDeletesPerRequest).Take(MaxDeletesPerRequest).ToArray());
            try
            {
                var outcome = await SendWithRetry(body, cancellationToken);
                upserted += outcome.Upserted;
                deleted += outcome.Deleted;
                stale += outcome.Stale?.Length ?? 0;
                notFound += outcome.NotFound?.Length ?? 0;
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                // Later chunks would most likely fail the same way; the next drip replays the lot (idempotent).
                logger.LogError(ex,
                    "D1 search write failed on request {Request} of {Requests} " +
                    "({Upserts} upsert(s), {Deletes} delete(s) in this call). Azure indexing is unaffected; the next drip retries. {Message}",
                    i + 1, requests, upserts.Count, deletes.Count, ex.Message);
                return new D1SearchWriteResult(true, false, upserted, deleted, stale, notFound, ex.Message);
            }
        }

        logger.LogInformation(
            "D1 search write: upserted {Upserted}, deleted {Deleted}, stale {Stale}, not-found {NotFound} ({Requests} request(s)).",
            upserted, deleted, stale, notFound, requests);
        return new D1SearchWriteResult(true, true, upserted, deleted, stale, notFound, null);
    }

    private Task<AdminDocsOutcome> SendWithRetry(AdminDocsRequest body, CancellationToken cancellationToken) =>
        WithRetry(() => SendOnce<AdminDocsOutcome>(HttpMethod.Post, Route, body, cancellationToken), cancellationToken);

    private async Task<T> WithRetry<T>(Func<Task<T>> send, CancellationToken cancellationToken)
    {
        try
        {
            return await send();
        }
        catch (Exception ex) when (IsRetryable(ex, cancellationToken))
        {
            logger.LogWarning("D1 search request failed ({Message}); retrying once.", ex.Message);
            await Task.Delay(TimeSpan.FromMilliseconds(Math.Max(0, _connection.RetryDelayMilliseconds)), timeProvider, cancellationToken);
            return await send();
        }
    }

    private async Task<T> SendOnce<T>(
        HttpMethod method,
        string relativeUri,
        object? body,
        CancellationToken cancellationToken) where T : class
    {
        var token = await tokenSource.GetToken(cancellationToken);
        using var request = new HttpRequestMessage(method, new Uri(_connection.Endpoint!, relativeUri));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body, body.GetType(), options: _json);
        }

        var client = httpClientFactory.CreateClient(HttpClientName);
        using var response = await client.SendAsync(request, cancellationToken);
        var text = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            if (response.StatusCode == HttpStatusCode.Unauthorized)
            {
                tokenSource.Invalidate();
            }

            var challenged = CloudflareChallengeResponse.LooksLikeBotChallenge(response.StatusCode, text);
            throw new D1SearchHttpException(response.StatusCode, Describe(response.StatusCode, text, challenged), challenged);
        }

        return JsonSerializer.Deserialize<T>(text, _json)
               ?? throw new D1SearchWriteException("The search index answered 200 with no body.");
    }

    private static string Describe(HttpStatusCode status, string body, bool challenged)
    {
        var hint = challenged
            ? " (Cloudflare Bot Fight challenge, the Worker never saw it: api:Endpoint must be the api Worker's " +
              "bypass host, Key Vault Api-Endpoint for the Functions)"
            : status switch
            {
                HttpStatusCode.Unauthorized =>
                    " (token rejected: wrong tenant or audience for this api Worker? With entra:Scope set, is the " +
                    "Worker set up for Entra tokens?)",
                HttpStatusCode.Forbidden =>
                    " (no write:search-index grant on this client, or no search app role on the managed identity? " +
                    "see the api Worker's log: search_admin.forbidden for Auth0, entra.forbidden for the managed identity)",
                _ => string.Empty
            };
        return $"HTTP {(int)status}{hint}: {CloudflareChallengeResponse.TruncateBody(body)}";
    }

    private static bool IsRetryable(Exception ex, CancellationToken cancellationToken) => ex switch
    {
        // A Cloudflare challenge repeats on retry, whatever its status.
        D1SearchHttpException { IsCloudflareChallenge: true } => false,
        D1SearchHttpException http => http.StatusCode is HttpStatusCode.TooManyRequests || (int)http.StatusCode >= 500,
        HttpRequestException => true,
        // HttpClient timeout surfaces as TaskCanceledException without our token being cancelled.
        TaskCanceledException => !cancellationToken.IsCancellationRequested,
        _ => false
    };

    /// <summary>
    /// The Worker rejects a request that names an id twice. The last upsert of an id wins; an id both upserted
    /// and deleted is upserted (the caller decided it is in the index); deletes are de-duplicated.
    /// </summary>
    public static (IReadOnlyList<D1SearchDocument> Upserts, IReadOnlyList<string> Deletes) Normalise(
        IEnumerable<D1SearchDocument> upserts,
        IEnumerable<string> deletes)
    {
        var byId = new Dictionary<string, D1SearchDocument>(StringComparer.Ordinal);
        foreach (var doc in upserts)
        {
            byId[doc.Id] = doc;
        }

        var deleteList = deletes
            .Where(id => !string.IsNullOrWhiteSpace(id) && !byId.ContainsKey(id))
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        return (byId.Values.ToArray(), deleteList);
    }

    private void LogUnusableOnce()
    {
        if (!_connection.Enabled || Interlocked.Exchange(ref _loggedUnusable, 1) == 1)
        {
            return;
        }

        if (_connection.UsesManagedIdentity)
        {
            logger.LogWarning("D1 search sync is enabled but has no api:Endpoint; nothing is sent.");
            return;
        }

        logger.LogWarning(
            "D1 search sync is enabled but has no api:Endpoint, auth0client Domain/Audience, or " +
            "d1Search ClientId/ClientSecret; nothing is sent " +
            "(RPP #1460: Key Vault SearchIndex-Writer-ClientId / -ClientSecret, applied by provision).");
    }

    private sealed record AdminDocsRequest(
        [property: JsonPropertyName("upserts")] D1SearchDocument[] Upserts,
        [property: JsonPropertyName("deletes")] string[] Deletes);

    private sealed record InventoryPage(
        [property: JsonPropertyName("items")] InventoryItem[]? Items,
        [property: JsonPropertyName("next")] string? Next);

    private sealed record InventoryItem(
        [property: JsonPropertyName("id")] string Id,
        [property: JsonPropertyName("modifiedAt")] long ModifiedAt);

    private sealed record AdminDocsOutcome(
        [property: JsonPropertyName("upserted")] int Upserted,
        [property: JsonPropertyName("deleted")] int Deleted,
        [property: JsonPropertyName("stale")] string[]? Stale,
        [property: JsonPropertyName("notFound")] string[]? NotFound);
}

public sealed class D1SearchHttpException(HttpStatusCode statusCode, string message, bool isCloudflareChallenge = false)
    : Exception(message)
{
    public HttpStatusCode StatusCode { get; } = statusCode;

    /// <summary>The response was Cloudflare challenge HTML (Bot Fight Mode), not the api Worker's answer.</summary>
    public bool IsCloudflareChallenge { get; } = isCloudflareChallenge;
}

/// <param name="Ran">The sync is active and there was something to send.</param>
/// <param name="Succeeded">Every request succeeded (true when nothing ran).</param>
/// <param name="Error">Why the write failed; null on success.</param>
public sealed record D1SearchWriteResult(
    bool Ran,
    bool Succeeded,
    int Upserted,
    int Deleted,
    int Stale,
    int NotFound,
    string? Error)
{
    /// <summary>Nothing sent: the sync is off or unconfigured, or the call had nothing to write.</summary>
    public static D1SearchWriteResult Skipped { get; } = new(false, true, 0, 0, 0, 0, null);
}
