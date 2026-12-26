using Elsa.Weaver.Core.Tools;

namespace Elsa.Weaver.Core.Proposals;

public interface IWeaverActionProposalExecutor
{
    Task<WeaverResult<WeaverProposalExecutionResult>> ExecuteAsync(WeaverActionProposal proposal, CancellationToken cancellationToken = default);

    Task<WeaverResult<WeaverProposalExecutionResult>> CompleteClientAsync(WeaverActionProposal proposal,
        WeaverClientAcknowledgement acknowledgement, CancellationToken cancellationToken = default);
}

public sealed record WeaverProposalExecutionResult(
    string ProposalId,
    bool Executed,
    string ResourceType,
    string ResourceId,
    string Summary)
{
    public string Message => Summary;
    public string Status { get; init; } = "executed";
    public WeaverPreparedToolInvocation? ClientInvocation { get; init; }
    public WeaverToolResult? ToolResult { get; init; }
}
