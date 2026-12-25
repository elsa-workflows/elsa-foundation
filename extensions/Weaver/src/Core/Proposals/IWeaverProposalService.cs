using Elsa.Weaver.Core.Tools;

namespace Elsa.Weaver.Core.Proposals;

public interface IWeaverProposalService
{
    Task<WeaverActionProposal> AddAsync(WeaverActionProposal proposal, CancellationToken cancellationToken = default);

    Task<WeaverActionProposal?> FindAsync(string proposalId, CancellationToken cancellationToken = default);

    Task<WeaverResult<WeaverActionProposal>> ApproveAsync(string proposalId, string actorId, string? expectedRevision = null, string? comment = null, CancellationToken cancellationToken = default);

    Task<WeaverResult<WeaverActionProposal>> DenyAsync(string proposalId, string actorId, string? reason, CancellationToken cancellationToken = default);

    Task<WeaverResult<WeaverProposalExecutionResult>> ExecuteAsync(string proposalId, string actorId, string? expectedRevision = null, CancellationToken cancellationToken = default);

    Task<WeaverResult<WeaverProposalExecutionResult>> AcknowledgeAsync(string sessionId, string invocationId, string actorId,
        WeaverClientAcknowledgement acknowledgement, CancellationToken cancellationToken = default);

    Task<WeaverToolResult?> FindResultAsync(string proposalId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Preview: the session that owns the proposal, or null when it is not found, resolved without hydrating that
    /// session, so the caller can authorize on the session's owner first. The default reads <see cref="FindAsync"/>.
    /// </summary>
    async Task<string?> FindSessionIdAsync(string proposalId, CancellationToken cancellationToken = default)
        => (await FindAsync(proposalId, cancellationToken))?.SessionId;

    /// <summary>
    /// Preview: the session's proposals with their current statuses, oldest first. The default refuses with
    /// <c>weaver.proposal.query_unsupported</c>.
    /// </summary>
    Task<WeaverResult<IReadOnlyList<WeaverActionProposal>>> ListAsync(string sessionId, CancellationToken cancellationToken = default)
        => Task.FromResult(WeaverResult<IReadOnlyList<WeaverActionProposal>>.Failure("weaver.proposal.query_unsupported",
            "The installed Weaver proposal service cannot list a session's proposals.", 409));

    /// <summary>
    /// Preview: records the owner's statement about a client-scope Uncertain operation on its proposal and releases only
    /// that operation's claim. It is not a receipt; a later truthful receipt still reconciles the operation. Repeating
    /// the same statement returns the proposal unchanged; a different statement is <c>weaver.invocation.resolution_conflict</c>.
    /// Any other operation is refused with <c>weaver.invocation.not_uncertain</c>. The default refuses with
    /// <c>weaver.invocation.resolution_unsupported</c>.
    /// </summary>
    Task<WeaverResult<WeaverActionProposal>> ResolveClientInvocationAsync(string sessionId, string invocationId, string actorId,
        WeaverOwnerResolutionClaim claim, CancellationToken cancellationToken = default)
        => Task.FromResult(WeaverResult<WeaverActionProposal>.Failure("weaver.invocation.resolution_unsupported",
            "The installed Weaver proposal service cannot record an owner's resolution.", 409));
}
