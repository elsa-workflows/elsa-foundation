using Elsa.AI.Core.Audit;
using Elsa.AI.Core.Sessions;
using Elsa.AI.Core.Tools;
using Microsoft.Extensions.Logging;

namespace Elsa.AI.Core.Proposals;

/// <summary>
/// Settles operations that were dispatched but whose outcome this process could not record. The record decides; nothing is
/// dispatched again.
/// </summary>
internal sealed class AssistantProposalReconciliation(InMemoryAssistantProposalStore store, InMemoryAssistantSessionService? owner, AssistantProposalJournal journal, ILogger? logger)
{
    /// <summary>
    /// Under the proposal gate: brings an operation whose outcome this process could not record in line with its record. The
    /// recorded proposal, version and outcome replace what this process holds; a record still Executing is settled Uncertain
    /// once (zero new effect, attributed to recovery). Returns the recorded outcome when the record already holds one past
    /// Executing (the outcome write committed although it reported a failure); null otherwise, and for any other proposal.
    /// </summary>
    public async Task<AssistantResult<AssistantProposalExecutionResult>?> ReconcileAsync(string proposalId)
    {
        if (owner is null || !store.Unsettled.TryGetValue(proposalId, out var sessionId)) return null;
        if (await owner.LoadProposalRecordAsync(sessionId, proposalId) is not { } recorded)
        {
            store.Unsettled.TryRemove(proposalId, out _);
            return null;
        }
        var proposal = recorded.Proposal;
        lock (store.Mutation)
        {
            store.Proposals[proposalId] = proposal;
            store.Versions[proposalId] = recorded.Version;
            if (recorded.Execution is { } execution) store.Executions[proposalId] = execution; else store.Executions.TryRemove(proposalId, out _);
            if (recorded.Result is { } result) store.Results[proposalId] = result; else store.Results.TryRemove(proposalId, out _);
            if (proposal.PreparedInvocation is { } invocation)
            {
                if (recorded.AcknowledgementDigest is { } digest) store.Acknowledgements[invocation.InvocationId] = digest;
                else store.Acknowledgements.TryRemove(invocation.InvocationId, out _);
            }
        }
        if (proposal.Status == AssistantActionProposalStatus.Executing && proposal.PreparedInvocation is { } prepared)
        {
            await journal.StoreOutcomeAsync(proposal, recorded.Version, AssistantResult<AssistantProposalExecutionResult>.Success(DefaultAssistantActionProposalExecutor.Uncertain(proposal,
                "The operation was dispatched, but its outcome could not be recorded. Its effect is uncertain and will not be replayed.")));
            await journal.AuditAsync(store.Proposals[proposalId], AssistantAuditEventKind.ProposalFailed, null,
                "The outcome of the dispatched operation could not be recorded; its effect is uncertain.", CancellationToken.None,
                new Dictionary<string, string>
                {
                    ["dispatch"] = prepared.ExecutionLocation == AssistantExecutionLocation.ClientWorkingState ? "client" : "server", ["effect"] = "possible",
                    [AssistantProposalRecovery.SettledBy] = AssistantProposalRecovery.Recovery
                });
        }
        else if (AssistantProposalJournal.Settled(proposal)) owner.ReleaseProposal(sessionId, proposalId);
        store.Unsettled.TryRemove(proposalId, out _);
        return proposal.Status != AssistantActionProposalStatus.Executing ? recorded.Execution : null;
    }

    /// <summary>The single audit record of an execution's recorded outcome.</summary>
    public Task AuditOutcomeAsync(string proposalId, AssistantResult<AssistantProposalExecutionResult> result, string? actorId,
        IReadOnlyDictionary<string, string>? metadata = null)
        => journal.AuditAsync(store.Proposals[proposalId], result.Value?.Executed == true ? AssistantAuditEventKind.ProposalExecuted
                : result.Value?.Status == "awaiting-client" ? AssistantAuditEventKind.ToolInvoked : AssistantAuditEventKind.ProposalFailed,
            actorId, result.Value?.Executed == true ? "The owning module supplied an observed effect receipt." : "Execution remains pending, refused or uncertain.",
            CancellationToken.None, metadata);

    /// <summary>
    /// Audits an outcome a reconcile found already recorded. An audit that cannot be emitted leaves the operation unsettled,
    /// so its next access reconciles it again and emits the owed record then (attributed to recovery); it never fails the caller.
    /// </summary>
    public async Task AuditOwedOutcomeAsync(string proposalId, AssistantResult<AssistantProposalExecutionResult> outcome, string? actorId,
        IReadOnlyDictionary<string, string>? metadata)
    {
        try { await AuditOutcomeAsync(proposalId, outcome, actorId, metadata); }
        catch (Exception failure) when (failure is not OperationCanceledException)
        {
            if (store.Proposals.TryGetValue(proposalId, out var proposal)) store.Unsettled[proposalId] = proposal.SessionId;
            logger?.LogError("The audit of a recorded outcome could not be emitted yet ({FailureType}); it is retried on the operation's next access.", failure.GetType().Name);
        }
    }

    /// <summary>
    /// Under the proposal gate: <see cref="ReconcileAsync"/>, then the audit of an outcome the record already held, with no
    /// actor and <c>settledBy=recovery</c>: a real effect is audited once even when its own write failed to answer.
    /// </summary>
    public async Task ReconcileAndAuditAsync(string proposalId)
    {
        if (await ReconcileAsync(proposalId) is { } recorded)
            await AuditOwedOutcomeAsync(proposalId, recorded, null, AssistantProposalEvents.Recovered);
    }

    /// <summary>
    /// Retries every operation of the session whose outcome could not be recorded. A retry that fails again leaves it
    /// unsettled (its claim keeps the session busy) for a later access; it never fails the caller.
    /// </summary>
    public async Task ReconcileSessionAsync(string sessionId, CancellationToken cancellationToken = default)
    {
        foreach (var proposalId in store.Unsettled.Where(x => x.Value == sessionId).Select(x => x.Key).ToArray())
        {
            try { await ReconcileGatedAsync(proposalId, cancellationToken); }
            catch (Exception failure) when (failure is not OperationCanceledException)
            {
                logger?.LogError("An unsettled operation of assistant session {SessionId} could not be settled yet ({FailureType}).", sessionId, failure.GetType().Name);
            }
        }
    }

    /// <summary><see cref="ReconcileAsync"/> for a caller that does not hold the proposal gate.</summary>
    public async Task ReconcileGatedAsync(string proposalId, CancellationToken cancellationToken)
    {
        if (!store.Unsettled.ContainsKey(proposalId)) return;
        var gate = store.Gate(proposalId);
        await gate.WaitAsync(cancellationToken);
        try { await ReconcileAndAuditAsync(proposalId); }
        finally { gate.Release(); }
    }
}
