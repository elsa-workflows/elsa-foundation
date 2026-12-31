namespace Elsa.AI.Core.Proposals;

/// <summary>
/// A proposal transition named a record version that is no longer recorded: another process changed the proposal after
/// this decision read it. The store refused the write and nothing was applied.
/// </summary>
internal sealed class AssistantProposalConflictException(string sessionId)
    : InvalidOperationException($"A proposal of assistant session '{sessionId}' changed after the decision read it; nothing was recorded.")
{
    public const string Code = "assistant.proposal.conflict";
}
