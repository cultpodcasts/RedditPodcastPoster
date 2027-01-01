namespace Api.Services.Proposals;

public enum ProposalReadStatus
{
    Found,

    /// <summary>No approval is in progress for the id.</summary>
    NotFound,

    /// <summary>The proposal could not be read for any other reason.</summary>
    Unreadable
}

public record ProposalReadResult(ProposalReadStatus Status, ClaimedProposal? Proposal = null);

public interface IProposalReader
{
    Task<ProposalReadResult> Read(Guid proposalId, CancellationToken cancellationToken);
}
