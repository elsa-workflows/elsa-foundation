using Elsa.Weaver.Core;
using Elsa.Weaver.Core.Audit;
using Elsa.Weaver.Core.Proposals;
using Elsa.Weaver.Core.Storage;
using Elsa.Weaver.Core.Tools;
using Elsa.Weaver.Tools;

namespace Elsa.Weaver.Proposals;

/// <summary>
/// Zero-effect lifecycle settlement of recorded proposals found when their session is hydrated (research R4). It
/// never executes, dispatches or replays anything, and is attributed to recovery, not to a user.
/// </summary>
internal static class WeaverProposalRecovery
{
    /// <summary>The audit metadata key that attributes a lifecycle outcome; recovery outcomes carry <see cref="Recovery"/>.</summary>
    internal const string SettledBy = "settledBy";
    internal const string Recovery = "recovery";

    internal sealed record Settlement(WeaverProposalRecord Record, string Summary, IReadOnlyDictionary<string, string> Outcome);

    /// <summary>
    /// A pending or approved operation past its deadline becomes Expired once, with zero effect. An operation that was
    /// Executing becomes Uncertain, and a dispatched client request past its deadline becomes Uncertain, never Expired.
    /// Anything else is left as recorded.
    /// </summary>
    internal static Settlement? Settle(WeaverProposalRecord record, DateTimeOffset now)
    {
        var proposal = record.Proposal;
        if (proposal.PreparedInvocation is not { } prepared) return null;
        if (proposal.Status is WeaverActionProposalStatus.AwaitingApproval or WeaverActionProposalStatus.Edited or WeaverActionProposalStatus.Approved
            && prepared.ExpiresAt <= now)
            return new(record with { Proposal = proposal with { Status = WeaverActionProposalStatus.Expired, UpdatedAt = now } },
                "The prepared operation expired before dispatch; no effect occurred.", Attributed(InMemoryWeaverProposalService.PreDispatchExpiryOutcome));
        if (proposal.Status == WeaverActionProposalStatus.Executing)
            return Uncertain(record, prepared, now, "The process stopped after dispatch, before an outcome was recorded. Its effect is uncertain and will not be replayed.",
                "The operation was dispatched when the process stopped; its effect is uncertain.", new Dictionary<string, string>
                {
                    ["dispatch"] = prepared.ExecutionLocation == WeaverExecutionLocation.ClientWorkingState ? "client" : "server", ["effect"] = "possible"
                });
        if (proposal.Status == WeaverActionProposalStatus.AwaitingClient && prepared.ExpiresAt <= now)
            return Uncertain(record, prepared, now, "The client request expired without an admitted receipt. Its effect is uncertain and will not be replayed.",
                "The pending client request reached its deadline without an admitted receipt; its effect is uncertain.",
                InMemoryWeaverProposalService.PendingClientDeadlineOutcome);
        return null;
    }

    /// <summary>The settlement's single correlated audit record, with no actor.</summary>
    internal static WeaverAuditEvent Audit(Settlement settlement, DateTimeOffset now)
        => InMemoryWeaverProposalService.Event(settlement.Record.Proposal, WeaverAuditEventKind.ProposalFailed, null, settlement.Summary, now, settlement.Outcome);

    private static Settlement Uncertain(WeaverProposalRecord record, WeaverPreparedToolInvocation prepared, DateTimeOffset now, string result, string audit,
        IReadOnlyDictionary<string, string> outcome)
    {
        var value = DefaultWeaverActionProposalExecutor.Uncertain(record.Proposal, result);
        var stamped = WeaverResultProvenance.Stamp(value.ToolResult!, prepared);
        return new(record with
        {
            Proposal = record.Proposal with { Status = WeaverActionProposalStatus.Uncertain, UpdatedAt = now, Result = stamped.Payload },
            Execution = WeaverResult<WeaverProposalExecutionResult>.Success(value with { ToolResult = stamped }),
            Result = stamped
        }, audit, Attributed(outcome));
    }

    private static IReadOnlyDictionary<string, string> Attributed(IReadOnlyDictionary<string, string> outcome)
        => new Dictionary<string, string>(outcome) { [SettledBy] = Recovery };
}
