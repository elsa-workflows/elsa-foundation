using Elsa.AI.Core.Tools;

namespace Elsa.AI.Core.Proposals;

public interface IAssistantProposalService
{
    Task<AssistantActionProposal> AddAsync(AssistantActionProposal proposal, CancellationToken cancellationToken = default);

    Task<AssistantActionProposal?> FindAsync(string proposalId, CancellationToken cancellationToken = default);

    Task<AssistantResult<AssistantActionProposal>> ApproveAsync(string proposalId, string actorId, string? expectedRevision = null, string? comment = null, CancellationToken cancellationToken = default);

    Task<AssistantResult<AssistantActionProposal>> DenyAsync(string proposalId, string actorId, string? reason, CancellationToken cancellationToken = default);

    Task<AssistantResult<AssistantProposalExecutionResult>> ExecuteAsync(string proposalId, string actorId, string? expectedRevision = null, CancellationToken cancellationToken = default);

    Task<AssistantResult<AssistantProposalExecutionResult>> AcknowledgeAsync(string sessionId, string invocationId, string actorId,
        AssistantClientAcknowledgement acknowledgement, CancellationToken cancellationToken = default);

    Task<AssistantToolResult?> FindResultAsync(string proposalId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Preview: the session that owns the proposal, or null when it is not found, resolved without hydrating that
    /// session, so the caller can authorize on the session's owner first. The default reads <see cref="FindAsync"/>.
    /// </summary>
    async Task<string?> FindSessionIdAsync(string proposalId, CancellationToken cancellationToken = default)
        => (await FindAsync(proposalId, cancellationToken))?.SessionId;

    /// <summary>
    /// Preview: the session's proposals with their current statuses, oldest first. The default refuses with
    /// <c>assistant.proposal.query_unsupported</c>.
    /// </summary>
    Task<AssistantResult<IReadOnlyList<AssistantActionProposal>>> ListAsync(string sessionId, CancellationToken cancellationToken = default)
        => Task.FromResult(AssistantResult<IReadOnlyList<AssistantActionProposal>>.Failure("assistant.proposal.query_unsupported",
            "The installed assistant proposal service cannot list a session's proposals.", 409));

    /// <summary>
    /// Preview: records the owner's statement about a client-scope Uncertain operation on its proposal and releases only
    /// that operation's claim. It is not a receipt; a later truthful receipt still reconciles the operation. Repeating
    /// the same statement returns the proposal unchanged; a different statement is <c>assistant.invocation.resolution_conflict</c>.
    /// Any other operation is refused with <c>assistant.invocation.not_uncertain</c>. The default refuses with
    /// <c>assistant.invocation.resolution_unsupported</c>.
    /// </summary>
    Task<AssistantResult<AssistantActionProposal>> ResolveClientInvocationAsync(string sessionId, string invocationId, string actorId,
        AssistantOwnerResolutionClaim claim, CancellationToken cancellationToken = default)
        => Task.FromResult(AssistantResult<AssistantActionProposal>.Failure("assistant.invocation.resolution_unsupported",
            "The installed assistant proposal service cannot record an owner's resolution.", 409));
}
