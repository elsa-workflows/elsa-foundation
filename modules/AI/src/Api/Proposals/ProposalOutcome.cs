using Elsa.AI.Core;
using Elsa.AI.Core.Proposals;

namespace Elsa.AI.Api.Proposals;

/// <summary>Answers a decision on a proposal that had already ended with how it ended, next to the error.</summary>
internal static class ProposalOutcome
{
    /// <summary>
    /// The decision's value. A refusal keeps its own code and status. When the proposal had ended without success, such as with 409
    /// assistant.proposal.policy_stale or assistant.proposal.expired, the refusal also carries that outcome.
    /// </summary>
    public static async Task<T> ValueOrOutcomeAsync<T>(this IAssistantProposalService proposals, AssistantResult<T> result, string proposalId, CancellationToken cancellationToken) =>
        result.Succeeded ? result.Value! : throw new AssistantRefusedException(result.Error!, await FindUnsuccessfulAsync(proposals, proposalId, cancellationToken));

    private static async Task<AssistantProposalExecutionResult?> FindUnsuccessfulAsync(IAssistantProposalService proposals, string proposalId, CancellationToken cancellationToken)
    {
        if (await proposals.FindAsync(proposalId, cancellationToken) is not { } proposal || Describe(proposal.Status) is not { } summary)
            return null;
        var retained = await proposals.FindResultAsync(proposalId, cancellationToken);
        return new(proposal.Id, false, proposal.ResourceTarget?.ResourceType ?? proposal.ResourceType ?? "unavailable",
            proposal.ResourceTarget?.ResourceId ?? proposal.ResourceId ?? string.Empty, retained?.Content ?? summary)
        {
            Status = proposal.Status.ToWireName(),
            ToolResult = retained
        };
    }

    private static string? Describe(AssistantActionProposalStatus status) => status switch
    {
        AssistantActionProposalStatus.Expired => "The prepared operation expired before dispatch.",
        AssistantActionProposalStatus.Denied => "The reviewed operation was denied before dispatch.",
        AssistantActionProposalStatus.Cancelled => "The prepared operation was cancelled before dispatch.",
        AssistantActionProposalStatus.Failed => "The operation ended with a failed outcome.",
        _ => null
    };
}
