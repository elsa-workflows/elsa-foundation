using Elsa.AI.Core.Audit;
using Elsa.AI.Core.Sessions;
using Elsa.AI.Core.Storage;
using Elsa.AI.Core.Tools;

namespace Elsa.AI.Core.Proposals;

/// <summary>Records what happens to a proposal: each transition as one write, its in-memory change and its audit record.</summary>
internal sealed class AssistantProposalJournal(InMemoryAssistantProposalStore store, InMemoryAssistantSessionService? owner, IAssistantAuditSink auditSink, TimeProvider clock)
{
    /// <summary>The proposal and the record version it holds, read together; null when this process holds no such proposal.</summary>
    public (AssistantActionProposal Proposal, long Version)? Observe(string proposalId)
    {
        lock (store.Mutation)
            return store.Proposals.TryGetValue(proposalId, out var proposal) ? (proposal, store.Versions.GetValueOrDefault(proposalId)) : null;
    }

    /// <summary>
    /// Records an execution outcome as one aggregate write: the retained outcome, its result or lifecycle envelope, the
    /// accepted acknowledgement (when <paramref name="acknowledgement"/> names one) and the proposal status. The claim is
    /// released afterwards when the outcome no longer depends on policy. A refusal without its own result records
    /// <paramref name="refusal"/> (or the executor's refusal) as its zero-effect lifecycle envelope.
    /// </summary>
    public async Task<AssistantResult<AssistantProposalExecutionResult>> StoreOutcomeAsync(AssistantActionProposal proposal, long version, AssistantResult<AssistantProposalExecutionResult> outcome,
        Func<AssistantResult<AssistantProposalExecutionResult>, string?>? acknowledgement = null, string? refusal = null)
    {
        if (outcome.Value?.Executed == true && (proposal.PreparedInvocation is not { } preparedInvocation
            || outcome.Value.ToolResult is not { } observed
            || !AssistantInvocationIntegrity.ValidReceipt(preparedInvocation, observed,
                preparedInvocation.ExecutionLocation == AssistantExecutionLocation.ClientWorkingState ? AssistantEffectScope.ClientWorkingState : AssistantEffectScope.ServerPersisted)))
            outcome = AssistantResult<AssistantProposalExecutionResult>.Success(DefaultAssistantActionProposalExecutor.Uncertain(proposal,
                "The executor reported success without a valid owning-resource receipt. Its effect is uncertain and will not be replayed."));
        if (proposal.PreparedInvocation is { } original && outcome.Value?.ToolResult is { } observedResult)
            outcome = outcome with { Value = outcome.Value with { ToolResult = AssistantResultProvenance.Stamp(observedResult, original) } };
        var value = outcome.Value;
        // Only the executor's own engine-owned signal is a pre-dispatch cancellation; a module returning the same
        // public code after dispatch is an ordinary refusal (Failed, refused lifecycle, claim released).
        var cancelled = DefaultAssistantActionProposalExecutor.IsCancelledBeforeDispatch(outcome);
        var status = cancelled ? AssistantActionProposalStatus.Cancelled
            : !outcome.Succeeded ? AssistantActionProposalStatus.Failed
            : value?.Executed == true ? AssistantActionProposalStatus.Executed
            : value?.Status == "awaiting-client" ? AssistantActionProposalStatus.AwaitingClient
            : value?.Status == "uncertain" ? AssistantActionProposalStatus.Uncertain
            : AssistantActionProposalStatus.Failed;
        var result = value?.ToolResult
            // Module disclosure owners admit only denied/refused/uncertain lifecycle envelopes; a cancellation
            // before dispatch is a zero-effect refusal of the original invocation.
            ?? (!outcome.Succeeded && proposal.PreparedInvocation is { } prepared
                ? DefaultAssistantActionProposalExecutor.LifecycleResult(prepared, "refused", cancelled
                    ? "The operation was cancelled before dispatch to its owning module. No effect occurred."
                    : refusal ?? "The owning executor refused application before reporting an effect.")
                : null);
        await TransitionAsync(proposal with { Status = status, UpdatedAt = clock.GetUtcNow(), Result = value?.ToolResult?.Payload },
            version, result, outcome, acknowledgement?.Invoke(outcome));
        return outcome;
    }

    /// <summary>
    /// Records one proposal transition (status, and optionally its result, outcome and accepted acknowledgement) as one
    /// awaited write, applies it, then releases the proposal's claim when the outcome no longer depends on policy.
    /// <paramref name="version"/> is the record version the transition was decided on: when the recorded version moved
    /// meanwhile the store refuses the write, nothing is applied, and <see cref="AssistantProposalConflictException"/> is
    /// thrown. Returns the version the transition recorded.
    /// </summary>
    public async Task<long> TransitionAsync(AssistantActionProposal proposal, long version, AssistantToolResult? result = null,
        AssistantResult<AssistantProposalExecutionResult>? execution = null, string? acknowledgement = null)
    {
        await CommitAsync(proposal.SessionId, fence => PlanTransition(proposal, version, fence, result, execution, acknowledgement));
        if (owner is not null && Settled(proposal))
            owner.ReleaseProposal(proposal.SessionId, proposal.Id);
        return version + 1;
    }

    /// <summary>One proposal transition's record write and the in-memory change applied after it succeeded.</summary>
    public AssistantSessionTransition<bool> PlanTransition(AssistantActionProposal proposal, long version, AssistantSessionFence? fence, AssistantToolResult? result = null,
        AssistantResult<AssistantProposalExecutionResult>? execution = null, string? acknowledgement = null)
    {
        var invocationId = proposal.PreparedInvocation?.InvocationId;
        var record = Record(proposal, version, execution, result, acknowledgement);
        return new(true, Write(fence, proposal.SessionId, record), () =>
        {
            lock (store.Mutation)
            {
                store.Versions[proposal.Id] = record.Version + 1;
                if (execution is not null) store.Executions[proposal.Id] = execution;
                if (result is not null) store.Results[proposal.Id] = result;
                if (acknowledgement is not null && invocationId is not null) store.Acknowledgements[invocationId] = acknowledgement;
                store.Proposals[proposal.Id] = proposal;
            }
        });
    }

    /// <summary>
    /// Runs one proposal transition through the owner: session write gate, awaited record write, then apply. Without
    /// the default owner the plan and its change run as one step under the proposal store's (re-entrant) monitor, in
    /// memory only. A planned transition always completes.
    /// </summary>
    public Task<T> CommitAsync<T>(string sessionId, Func<AssistantSessionFence?, AssistantSessionTransition<T>> plan)
    {
        if (owner is not null) return owner.CommitAsync(sessionId, plan, CancellationToken.None);
        // Without the owner's session gate, the plan and its change are one step under the proposal store's monitor.
        lock (store.Mutation)
        {
            var planned = plan(null);
            planned.Apply?.Invoke();
            return Task.FromResult(planned.Result);
        }
    }

    public static AssistantSessionRecordWrite? Write(AssistantSessionFence? fence, string sessionId, AssistantProposalRecord record, IReadOnlyList<AssistantSessionUniqueKey>? keys = null)
        => fence is null ? null : new(sessionId, fence) { Proposals = [record], Keys = keys ?? [] };

    /// <summary>
    /// The proposal's complete record after a transition decided on <paramref name="version"/> (0 for a new proposal);
    /// members the transition does not change keep their retained values.
    /// </summary>
    public AssistantProposalRecord Record(AssistantActionProposal proposal, long version, AssistantResult<AssistantProposalExecutionResult>? execution = null,
        AssistantToolResult? result = null, string? acknowledgement = null) => new(proposal)
    {
        Execution = execution ?? store.Executions.GetValueOrDefault(proposal.Id),
        Result = result ?? store.Results.GetValueOrDefault(proposal.Id),
        AcknowledgementDigest = acknowledgement ?? (proposal.PreparedInvocation is { } prepared ? store.Acknowledgements.GetValueOrDefault(prepared.InvocationId) : null),
        Version = version
    };

    /// <summary>
    /// Executed (validated receipt), Denied, Expired, Failed (refused), Cancelled and server-scope Uncertain settle.
    /// AwaitingClient retains its claim; client-scope Uncertain retains it until the originating continuation consumes it
    /// or its owner resolves it.
    /// </summary>
    public static bool Settled(AssistantActionProposal proposal) => proposal.Status switch
    {
        AssistantActionProposalStatus.Executed or AssistantActionProposalStatus.Denied or AssistantActionProposalStatus.Expired
            or AssistantActionProposalStatus.Failed or AssistantActionProposalStatus.Cancelled => true,
        AssistantActionProposalStatus.Uncertain => proposal.PreparedInvocation?.ExecutionLocation != AssistantExecutionLocation.ClientWorkingState
            || proposal.OwnerResolution is not null,
        _ => false
    };

    /// <summary>
    /// Under the proposal gate: records the one pre-dispatch expiry (zero effect), releases the proposal claim
    /// and emits its single correlated audit event. Later attempts observe the retained Expired status.
    /// </summary>
    public async Task ExpireBeforeDispatchAsync(AssistantActionProposal proposal, long version, string? actorId)
    {
        var expired = proposal with { Status = AssistantActionProposalStatus.Expired, UpdatedAt = clock.GetUtcNow() };
        await TransitionAsync(expired, version);
        await AuditAsync(expired, AssistantAuditEventKind.ProposalFailed, actorId, "The prepared operation expired before dispatch; no effect occurred.",
            CancellationToken.None, AssistantProposalEvents.PreDispatchExpiry);
    }

    /// <summary>
    /// Under the proposal gate: a dispatched client request whose lifetime or contract ended without an admitted
    /// receipt becomes Uncertain (possible effect). It is never Expired and is never reissued.
    /// </summary>
    public async Task<AssistantResult<AssistantProposalExecutionResult>> SettlePendingClientAsync(AssistantActionProposal proposal, long version, string? actorId, bool deadline, string summary)
    {
        var outcome = await StoreOutcomeAsync(proposal, version, AssistantResult<AssistantProposalExecutionResult>.Success(DefaultAssistantActionProposalExecutor.Uncertain(proposal, summary)));
        await AuditAsync(store.Proposals[proposal.Id], AssistantAuditEventKind.ProposalFailed, actorId, deadline
                ? "The pending client request reached its deadline without an admitted receipt; its effect is uncertain."
                : "The pending client request lost its reviewed contract or authority; its effect is uncertain.",
            CancellationToken.None, deadline ? AssistantProposalEvents.PendingClientDeadline : AssistantProposalEvents.PendingClientWithdrawn);
        return outcome;
    }

    public Task AuditAsync(AssistantActionProposal proposal, AssistantAuditEventKind kind, string? actorId, string summary, CancellationToken cancellationToken,
        IReadOnlyDictionary<string, string>? outcome = null)
        => auditSink.EmitAsync(AssistantProposalEvents.Create(proposal, kind, actorId, summary, clock.GetUtcNow(), outcome), cancellationToken);

    /// <summary>The single audit record of an execution's recorded outcome.</summary>
    public Task AuditOutcomeAsync(string proposalId, AssistantResult<AssistantProposalExecutionResult> result, string? actorId,
        IReadOnlyDictionary<string, string>? metadata = null)
        => AuditAsync(store.Proposals[proposalId], result.Value?.Executed == true ? AssistantAuditEventKind.ProposalExecuted
                : result.Value?.Status == "awaiting-client" ? AssistantAuditEventKind.ToolInvoked : AssistantAuditEventKind.ProposalFailed,
            actorId, result.Value?.Executed == true ? "The owning module supplied an observed effect receipt." : "Execution remains pending, refused or uncertain.",
            CancellationToken.None, metadata);
}
