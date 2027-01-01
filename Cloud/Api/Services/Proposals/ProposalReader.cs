using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RedditPodcastPoster.EdgeApi.Configuration;
using RedditPodcastPoster.EdgeApi.Identity;

namespace Api.Services.Proposals;

/// <summary>
/// Reads a claimed proposal from the api Worker with the Functions' managed identity (Entra app role
/// <c>Proposals.Read</c>). There is no Auth0 fallback: with <c>entra:Scope</c> off the proposal is unreadable.
/// </summary>
public class ProposalReader(
    HttpClient httpClient,
    IApiWorkerIdentityToken identityToken,
    IOptions<ApiOptions> apiOptions,
    ILogger<ProposalReader> logger) : IProposalReader
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly ProposalReadResult Unreadable = new(ProposalReadStatus.Unreadable);

    public async Task<ProposalReadResult> Read(Guid proposalId, CancellationToken cancellationToken)
    {
        if (!identityToken.IsEnabled)
        {
            logger.LogError(
                "EpisodeProposalApply: proposal {ProposalId} cannot be read without the managed identity (entra:Scope).",
                proposalId);
            return Unreadable;
        }

        try
        {
            using var request = new HttpRequestMessage(
                HttpMethod.Get, new Uri(apiOptions.Value.Endpoint, $"private/proposals/{proposalId:D}"));
            request.Headers.Authorization = new AuthenticationHeaderValue(
                "Bearer", await identityToken.GetToken(cancellationToken));
            using var response = await httpClient.SendAsync(request, cancellationToken);
            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                return new ProposalReadResult(ProposalReadStatus.NotFound);
            }

            if (response.StatusCode != HttpStatusCode.OK)
            {
                logger.LogError(
                    "EpisodeProposalApply: reading proposal {ProposalId} answered {StatusCode}.",
                    proposalId, (int)response.StatusCode);
                return Unreadable;
            }

            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            var proposal = JsonSerializer.Deserialize<ClaimedProposal>(body, Json);
            if (proposal is null || proposal.Id != proposalId)
            {
                logger.LogError(
                    "EpisodeProposalApply: the body read for proposal {ProposalId} is not that proposal.", proposalId);
                return Unreadable;
            }

            return new ProposalReadResult(ProposalReadStatus.Found, proposal);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            logger.LogError(ex, "EpisodeProposalApply: reading proposal {ProposalId} failed.", proposalId);
            return Unreadable;
        }
    }
}
