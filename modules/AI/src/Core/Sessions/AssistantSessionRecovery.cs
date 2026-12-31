using Elsa.AI.Core.Audit;
using Elsa.AI.Core.Policy;
using Elsa.AI.Core.Proposals;
using Elsa.AI.Core.Storage;
using Elsa.AI.Core.Turns;

namespace Elsa.AI.Core.Sessions;

/// <summary>What a session's recorded facts decide when a process takes the session over.</summary>
internal static class AssistantSessionRecovery
{
    /// <summary>
    /// The zero-effect outcomes the recorded facts decide at hydration (research R4): an expired session is closed, a
    /// prompt that was streaming without a pause is interrupted, and overdue or in-flight proposals settle. Settlement
    /// takes no proposal gate; it applies only to the recorded status it read.
    /// </summary>
    public static (AssistantSessionRecord Record, IReadOnlyList<AssistantMessage> Messages, AssistantSessionRecordWrite? Write, IReadOnlyList<AssistantAuditEvent> Audits) Settle(
        AssistantSessionRecord record, IReadOnlyList<AssistantMessage> hydrated, AssistantSessionFence fence, DateTimeOffset now)
    {
        AssistantSession? closed = null;
        if (record.Session.Status == AssistantSessionStatus.Active && record.Session.ExpiresAt is { } expires && expires <= now)
            closed = record.Session with { Status = AssistantSessionStatus.Expired, UpdatedAt = now };
        var interrupted = hydrated
            .Where(x => x.Status == AssistantMessageStatus.Streaming && x.Id != record.PausedTurn?.Turn.SourceMessageId)
            .Select(x => x with { Status = AssistantMessageStatus.Cancelled, CompletedAt = now, StatusReason = AssistantMessageStatusReasons.Interrupted })
            .ToArray();
        // Each settlement writes from the version it read, so a concurrent change refuses it instead of being overwritten.
        var settlements = record.Proposals.Select(x => AssistantProposalRecovery.Settle(x, now)).OfType<AssistantProposalRecovery.Settlement>().ToArray();
        if (closed is null && interrupted.Length == 0 && settlements.Length == 0)
            return (record, hydrated, null, []);

        var messages = hydrated.Select(x => interrupted.FirstOrDefault(y => y.Id == x.Id) ?? x).ToArray();
        var proposals = record.Proposals.Select(x => settlements.FirstOrDefault(y => y.Record.Proposal.Id == x.Proposal.Id) is { } settled
            ? settled.Record with { Version = settled.Record.Version + 1 } : x).ToArray();
        var recovered = record with { Session = closed ?? record.Session, Proposals = proposals };
        var audits = settlements.Select(x => AssistantProposalRecovery.Audit(x, now)).ToArray();
        return (recovered, messages, new AssistantSessionRecordWrite(record.Session.Id, fence)
        {
            Session = closed, Messages = interrupted.Select(AssistantRecordedHistory.ToRecord).ToArray(), Proposals = settlements.Select(x => x.Record).ToArray()
        }, audits);
    }

    /// <summary>
    /// Rebuilds the claims the recorded facts imply (research R4): a Prompt claim per pending prompt, the Pause claim of
    /// a paused turn, and a Proposal claim per unsettled prepared proposal with its deadline, dispatched when its request
    /// already left. Foreground and Preparation claims never survive a process.
    /// </summary>
    public static void RebuildClaims(LoadedAssistantSession row, IReadOnlyList<AssistantMessage> messages, AssistantPausedTurn? paused, IReadOnlyList<AssistantProposalRecord> proposals)
    {
        foreach (var prompt in messages.Where(x => x.Role == AssistantMessageRole.User && x.Status == AssistantMessageStatus.Pending))
            row.Bind(row.NewClaim(AssistantSessionClaimKind.Prompt, null), LoadedAssistantSession.PromptKey(prompt.Id));
        if (paused is not null)
            row.EnsurePause();
        foreach (var proposal in proposals.Select(x => x.Proposal))
        {
            if (proposal.PreparedInvocation is not { } prepared || AssistantProposalJournal.Settled(proposal)) continue;
            var claim = row.NewClaim(AssistantSessionClaimKind.Proposal, prepared.ExpiresAt);
            claim.Dispatched = proposal.Status is AssistantActionProposalStatus.Executing or AssistantActionProposalStatus.AwaitingClient
                or AssistantActionProposalStatus.Uncertain;
            row.Bind(claim, LoadedAssistantSession.ProposalKey(proposal.Id));
        }
    }
}
