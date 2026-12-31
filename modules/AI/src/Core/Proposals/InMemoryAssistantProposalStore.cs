using System.Collections.Concurrent;
using Elsa.AI.Core.Storage;
using Elsa.AI.Core.Tools;

namespace Elsa.AI.Core.Proposals;

/// <summary>Process-lifetime data only. Scoped execution services and browser callbacks are never captured.</summary>
internal sealed class InMemoryAssistantProposalStore
{
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _gates = new(StringComparer.Ordinal);

    public object Mutation { get; } = new();
    public ConcurrentDictionary<string, AssistantActionProposal> Proposals { get; } = new(StringComparer.Ordinal);
    public ConcurrentDictionary<string, string> InvocationProposals { get; } = new(StringComparer.Ordinal);
    public ConcurrentDictionary<string, string> CallProposals { get; } = new(StringComparer.Ordinal);
    public ConcurrentDictionary<string, string> CallInputs { get; } = new(StringComparer.Ordinal);
    public ConcurrentDictionary<string, string> TurnMutations { get; } = new(StringComparer.Ordinal);
    public ConcurrentDictionary<string, AssistantResult<AssistantProposalExecutionResult>> Executions { get; } = new(StringComparer.Ordinal);
    public ConcurrentDictionary<string, AssistantToolResult> Results { get; } = new(StringComparer.Ordinal);
    public ConcurrentDictionary<string, string> Acknowledgements { get; } = new(StringComparer.Ordinal);
    /// <summary>The recorded version of each proposal record this process read or wrote (<see cref="AssistantProposalRecord.Version"/>).</summary>
    public ConcurrentDictionary<string, long> Versions { get; } = new(StringComparer.Ordinal);
    /// <summary>
    /// Dispatched operations whose outcome this process could not record, by proposal id (value: session id). Each is brought
    /// in line with its record, and settled Uncertain when the record still says Executing, before anything acts on it again.
    /// </summary>
    public ConcurrentDictionary<string, string> Unsettled { get; } = new(StringComparer.Ordinal);

    /// <summary>The gate that orders the decisions on one proposal, or the preparations of one tool call.</summary>
    public SemaphoreSlim Gate(string key) => _gates.GetOrAdd(key, _ => new(1, 1));

    /// <summary>Loads a session's recorded proposals, outcomes and duplicate-detection keys.</summary>
    public void Load(AssistantSessionRecord record)
    {
        lock (Mutation)
        {
            foreach (var recorded in record.Proposals)
            {
                var proposal = recorded.Proposal;
                Proposals[proposal.Id] = proposal;
                Versions[proposal.Id] = recorded.Version;
                if (recorded.Execution is { } execution) Executions[proposal.Id] = execution;
                if (recorded.Result is { } result) Results[proposal.Id] = result;
                if (recorded.AcknowledgementDigest is { } digest && proposal.PreparedInvocation is { } prepared)
                    Acknowledgements[prepared.InvocationId] = digest;
            }
            foreach (var key in record.Keys)
            {
                var index = key.Kind switch
                {
                    AssistantSessionKeyKinds.Call => CallProposals,
                    AssistantSessionKeyKinds.Invocation => InvocationProposals,
                    AssistantSessionKeyKinds.TurnMutation => TurnMutations,
                    AssistantSessionKeyKinds.CallInput => CallInputs,
                    _ => null
                };
                index?[key.Key] = key.Value;
            }
        }
    }

    /// <summary>
    /// Forgets everything this process loaded for a session it no longer owns, so nothing read before the loss is acted on;
    /// the next access hydrates the session's recorded state again. Call it under <see cref="Mutation"/>.
    /// </summary>
    public void Forget(string sessionId)
    {
        var proposals = Proposals.Values.Where(x => x.SessionId == sessionId).ToArray();
        var ids = proposals.Select(x => x.Id).ToHashSet(StringComparer.Ordinal);
        var calls = CallProposals.Where(x => ids.Contains(x.Value)).Select(x => x.Key).ToHashSet(StringComparer.Ordinal);
        foreach (var proposal in proposals)
        {
            Proposals.TryRemove(proposal.Id, out _);
            Executions.TryRemove(proposal.Id, out _);
            Results.TryRemove(proposal.Id, out _);
            Versions.TryRemove(proposal.Id, out _);
            Unsettled.TryRemove(proposal.Id, out _);
            if (proposal.PreparedInvocation is { } prepared) Acknowledgements.TryRemove(prepared.InvocationId, out _);
        }
        foreach (var (invocationId, _) in InvocationProposals.Where(x => ids.Contains(x.Value)).ToArray()) InvocationProposals.TryRemove(invocationId, out _);
        foreach (var call in calls)
        {
            CallProposals.TryRemove(call, out _);
            CallInputs.TryRemove(call, out _);
        }
        foreach (var (turn, _) in TurnMutations.Where(x => calls.Contains(x.Value)).ToArray()) TurnMutations.TryRemove(turn, out _);
    }
}

/// <summary>The duplicate-detection keys of one prepared tool call, recorded together with its proposal.</summary>
internal sealed record AssistantPreparedCallKeys(string TurnKey, string CallKey, string InputDigest);

/// <summary>The outcome of a proposal insertion: the inserted or original proposal, or a refused turn mutation.</summary>
internal sealed record AssistantProposalInsertion(AssistantActionProposal? Proposal, bool Inserted)
{
    /// <summary>The turn already owns another call's mutation; nothing was recorded.</summary>
    public static AssistantProposalInsertion TurnMutationRefused { get; } = new(null, false);
}
