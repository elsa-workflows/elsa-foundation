using Elsa.AI.Core.Tools;

namespace Elsa.AI.Core.Proposals;

public interface IAssistantActionProposalExecutor
{
    Task<AssistantResult<AssistantProposalExecutionResult>> ExecuteAsync(AssistantActionProposal proposal, CancellationToken cancellationToken = default);

    Task<AssistantResult<AssistantProposalExecutionResult>> CompleteClientAsync(AssistantActionProposal proposal,
        AssistantClientAcknowledgement acknowledgement, CancellationToken cancellationToken = default);
}

public sealed record AssistantProposalExecutionResult(
    string ProposalId,
    bool Executed,
    string ResourceType,
    string ResourceId,
    string Summary)
{
    public string Message => Summary;
    public string Status { get; init; } = "executed";
    public AssistantPreparedToolInvocation? ClientInvocation { get; init; }
    public AssistantToolResult? ToolResult { get; init; }
}
