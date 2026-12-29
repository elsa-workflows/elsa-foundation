using Elsa.AI.Core;
using Elsa.AI.Core.Audit;
using Elsa.AI.Core.Proposals;
using Elsa.AI.Core.Storage;
using Elsa.AI.Core.Tools;
using Elsa.AI.Tools;

namespace Elsa.AI.Proposals;

/// <summary>
/// Zero-effect lifecycle settlement of recorded proposals found when their session is hydrated (research R4). It
/// never executes, dispatches or replays anything, and is attributed to recovery, not to a user.
/// </summary>
internal static class AssistantProposalRecovery
{
    /// <summary>The audit metadata key that attributes a lifecycle outcome; recovery outcomes carry <see cref="Recovery"/>.</summary>
    internal const string SettledBy = "settledBy";
    internal const string Recovery = "recovery";

    internal sealed record Settlement(AssistantProposalRecord Record, string Summary, IReadOnlyDictionary<string, string> Outcome);

    /// <summary>
    /// A pending or approved operation past its deadline becomes Expired once, with zero effect. An operation that was
    /// Executing becomes Uncertain, and a dispatched client request past its deadline becomes Uncertain, never Expired.
    /// Anything else is left as recorded.
    /// </summary>
    internal static Settlement? Settle(AssistantProposalRecord record, DateTimeOffset now)
    {
        var proposal = record.Proposal;
        if (proposal.PreparedInvocation is not { } prepared) return null;
        if (proposal.Status is AssistantActionProposalStatus.AwaitingApproval or AssistantActionProposalStatus.Edited or AssistantActionProposalStatus.Approved
            && prepared.ExpiresAt <= now)
            return new(record with { Proposal = proposal with { Status = AssistantActionProposalStatus.Expired, UpdatedAt = now } },
                "The prepared operation expired before dispatch; no effect occurred.", Attributed(InMemoryAssistantProposalService.PreDispatchExpiryOutcome));
        if (proposal.Status == AssistantActionProposalStatus.Executing)
            return Uncertain(record, prepared, now, "The process stopped after dispatch, before an outcome was recorded. Its effect is uncertain and will not be replayed.",
                "The operation was dispatched when the process stopped; its effect is uncertain.", new Dictionary<string, string>
                {
                    ["dispatch"] = prepared.ExecutionLocation == AssistantExecutionLocation.ClientWorkingState ? "client" : "server", ["effect"] = "possible"
                });
        if (proposal.Status == AssistantActionProposalStatus.AwaitingClient && prepared.ExpiresAt <= now)
            return Uncertain(record, prepared, now, "The client request expired without an admitted receipt. Its effect is uncertain and will not be replayed.",
                "The pending client request reached its deadline without an admitted receipt; its effect is uncertain.",
                InMemoryAssistantProposalService.PendingClientDeadlineOutcome);
        return null;
    }

    /// <summary>The settlement's single correlated audit record, with no actor.</summary>
    internal static AssistantAuditEvent Audit(Settlement settlement, DateTimeOffset now)
        => InMemoryAssistantProposalService.Event(settlement.Record.Proposal, AssistantAuditEventKind.ProposalFailed, null, settlement.Summary, now, settlement.Outcome);

    private static Settlement Uncertain(AssistantProposalRecord record, AssistantPreparedToolInvocation prepared, DateTimeOffset now, string result, string audit,
        IReadOnlyDictionary<string, string> outcome)
    {
        var value = DefaultAssistantActionProposalExecutor.Uncertain(record.Proposal, result);
        var stamped = AssistantResultProvenance.Stamp(value.ToolResult!, prepared);
        return new(record with
        {
            Proposal = record.Proposal with { Status = AssistantActionProposalStatus.Uncertain, UpdatedAt = now, Result = stamped.Payload },
            Execution = AssistantResult<AssistantProposalExecutionResult>.Success(value with { ToolResult = stamped }),
            Result = stamped
        }, audit, Attributed(outcome));
    }

    private static IReadOnlyDictionary<string, string> Attributed(IReadOnlyDictionary<string, string> outcome)
        => new Dictionary<string, string>(outcome) { [SettledBy] = Recovery };
}
