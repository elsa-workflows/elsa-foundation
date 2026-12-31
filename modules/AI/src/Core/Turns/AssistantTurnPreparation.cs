using Elsa.AI.Core.Context;
using Elsa.AI.Core.Contributions;
using Elsa.AI.Core.Proposals;
using Elsa.AI.Core.Sessions;
using Elsa.AI.Core.Tools;
using static Elsa.AI.Core.Turns.AssistantTurnEvents;

namespace Elsa.AI.Core.Turns;

/// <summary>
/// Selects what a turn answers: the retained receipt of a paused turn, or the session's pending prompt.
/// </summary>
internal sealed class AssistantTurnPreparation(
    IAssistantSessionService sessions,
    IAssistantTurnStateStore stateStore,
    IAssistantProposalService proposals,
    AssistantTurnAdmission admission,
    AssistantTurnJournal journal)
{
    public async Task<PreparedAssistantTurn> PrepareAsync(AssistantSession session, CancellationToken cancellationToken,
        Action<AssistantMessage, bool, string?> rememberSource)
    {
        var messages = await sessions.ListMessagesAsync(session.Id, cancellationToken);
        if (await stateStore.FindAsync(session.Id, cancellationToken) is { } paused)
        {
            var source = messages.FirstOrDefault(x => x.Id == paused.SourceMessageId);
            if (source is null) return PreparedAssistantTurn.Fail(Error("assistant.turn.source_missing", "The pending turn's source message is unavailable.", 409));
            rememberSource(source, true, paused.ProposalId);
            if (!source.HasDisclosureProvenance)
                return Rejected(source, "assistant.history.provenance_unavailable", "The retained turn predates complete disclosure provenance. Start a fresh session.", 409);
            if (!AssistantDisclosureHistory.PauseHistoryMatches(paused))
                return Rejected(source, "assistant.history.provenance_unavailable", "The paused transcript has incomplete disclosure history. Its accepted operation and receipt remain retained and cannot be replayed.", 409) with { KeepPause = true };
            // Reading the result also advances an expired dispatched client request to explicit
            // uncertainty. Do that before checking pending state, including on stream reconnect.
            var storedResult = await proposals.FindResultAsync(paused.ProposalId, cancellationToken);
            var proposal = await proposals.FindAsync(paused.ProposalId, cancellationToken);
            if (proposal is null || proposal.Status is AssistantActionProposalStatus.AwaitingApproval or AssistantActionProposalStatus.Approved or AssistantActionProposalStatus.Executing or AssistantActionProposalStatus.AwaitingClient)
                return PreparedAssistantTurn.Fail(Error("assistant.turn.awaiting_review", "The original turn remains pending; resolve its proposal before continuing.", 409));
            var result = storedResult
                ?? new AssistantToolResult(paused.ToolCallId, paused.ToolName, false, $"The reviewed invocation has status {proposal.Status}; no applied result is available.");
            if (storedResult is not null)
            {
                if (proposal.PreparedInvocation is not { } original || original.ToolName != storedResult.ToolName
                    || original.ToolCallId != storedResult.ToolCallId || original.ActorId != session.ActorId || original.TenantId != session.TenantId)
                    return Rejected(source, "assistant.result.provenance_unavailable", "The retained result's original preparation cannot be established.", 409);
                result = AssistantResultProvenance.Stamp(storedResult, original);
                try { await journal.RecordToolResultAsync(session.Id, paused.Context, result); }
                catch (AssistantContributionException expected) when (expected.InnerException is null)
                {
                    return Rejected(source, "assistant.result.provenance_unavailable", "The observed receipt is retained, but its session provenance could not be recorded. Retry after storage is available.", 503) with { KeepPause = true };
                }
            }
            var results = paused.DisclosureResults.Append(result).ToArray();
            // Recording the receipt above was a write; the continuation's one pass starts after it.
            var pass = new AssistantAdmissionPass();
            var historyError = await admission.AuthorizeHistoryAsync(session, messages.Where(x => x.Id != source.Id), pass, cancellationToken);
            if (historyError is not null) return Rejected(source, historyError) with { KeepPause = historyError.StatusCode >= 500 };
            historyError = await admission.AuthorizeDisclosuresAsync(session, paused.DisclosureHistory!, pass, cancellationToken);
            if (historyError is not null) return Rejected(source, historyError) with { KeepPause = historyError.StatusCode >= 500 };
            var cumulative = DisclosureHistoryFor(messages, paused.DisclosureHistory);
            if (cumulative.Error is not null) return Rejected(source, cumulative.Error) with { KeepPause = true };
            var admitted = await admission.AdmitAsync(session, paused.Context, results, true, false, pass, cancellationToken);
            if (!admitted.Succeeded || admitted.Value is null) return Rejected(source, admitted.Error!) with { KeepPause = admitted.Error!.StatusCode >= 500 };
            IReadOnlyList<AssistantTurnMessage> history = [.. paused.History, ToolResultMessages.Create(result)];
            return new(source, history, [result], 0, admitted.Value.Attachments, true, null)
            { Diagnostics = admitted.Value.Diagnostics, DisclosureResults = results, DisclosureHistory = cumulative.History };
        }
        var latest = messages.LastOrDefault(x => x.Role == AssistantMessageRole.User && x.Status == AssistantMessageStatus.Pending);
        if (latest is null) return PreparedAssistantTurn.Fail(Error("assistant.message.no_pending", "There is no new prompt or retained receipt continuation to run.", 409));
        rememberSource(latest, false, null);
        if (!latest.HasDisclosureProvenance)
            return Rejected(latest, "assistant.history.provenance_unavailable", "The current message store does not preserve complete disclosure provenance. Start a fresh supported session.", 409);
        // A new prompt's one pass: its history and its current context, before the start is written.
        var promptPass = new AssistantAdmissionPass();
        var priorError = await admission.AuthorizeHistoryAsync(session, messages.Where(x => x.Id != latest.Id), promptPass, cancellationToken);
        if (priorError is not null) return Rejected(latest, priorError);
        var inherited = DisclosureHistoryFor(messages);
        if (inherited.Error is not null) return Rejected(latest, inherited.Error);
        var current = await admission.AdmitAsync(session, latest.Context, [], false, false, promptPass, cancellationToken);
        if (!current.Succeeded || current.Value is null) return Rejected(latest, current.Error!);
        var initial = AcceptedProviderHistory(messages)
            .Where(x => x.Role != AssistantMessageRole.Assistant || x.Content.Length > 0 || x.DisclosureHistory is null)
            .Select(x => x.Role == AssistantMessageRole.Tool && x.ToolResults.Count == 1
                ? ToolResultMessages.Create(x.ToolResults[0])
                : new AssistantTurnMessage(x.Role, x.Content)).ToList();
        return new(latest, initial, [], 0, current.Value.Attachments, false, null)
        { Diagnostics = current.Value.Diagnostics, DisclosureHistory = inherited.History };
    }

    /// <summary>
    /// The transcript a provider may treat as accepted conversation (FR-021): a Cancelled prompt (interrupted, withdrawn or
    /// stopped) and the Failed partial assistant text of its turn are left out; they stay in Elsa's transcript. Recorded
    /// tool receipts are real accepted outcomes and stay in.
    /// </summary>
    private static IEnumerable<AssistantMessage> AcceptedProviderHistory(IEnumerable<AssistantMessage> messages)
    {
        var excludedTurn = false;
        foreach (var message in messages.Where(x => x.Role is AssistantMessageRole.User or AssistantMessageRole.Assistant or AssistantMessageRole.System or AssistantMessageRole.Tool))
        {
            if (message.Role == AssistantMessageRole.User)
            {
                excludedTurn = message.Status == AssistantMessageStatus.Cancelled;
                if (excludedTurn) continue;
            }
            else if (excludedTurn && message.Role == AssistantMessageRole.Assistant && message.Status == AssistantMessageStatus.Failed)
                continue;
            yield return message;
        }
    }

    private static (IReadOnlyList<AssistantDisclosureSnapshot> History, AssistantError? Error) DisclosureHistoryFor(
        IEnumerable<AssistantMessage> messages, IReadOnlyList<AssistantDisclosureSnapshot>? retained = null)
    {
        var history = new AssistantDisclosureHistory();
        if (retained is not null && history.Add(retained) is { } retainedError) return ([], retainedError);
        foreach (var message in messages.Where(x => x.Role is AssistantMessageRole.User or AssistantMessageRole.Assistant or AssistantMessageRole.System or AssistantMessageRole.Tool))
        {
            var error = message.DisclosureHistory is { } previous
                ? history.Add(previous) : history.Add(message.Context, message.ToolResults);
            if (error is not null) return ([], error);
        }
        return (history.Snapshots, null);
    }

    private static PreparedAssistantTurn Rejected(AssistantMessage source, AssistantError error)
        => new(source, [], [], 0, [], false, Error(error))
        { Diagnostics = [new("host", error.Code, error.Message, true)] };

    private static PreparedAssistantTurn Rejected(AssistantMessage source, string code, string message, int status)
        => Rejected(source, new AssistantError(code, message, status));
}
