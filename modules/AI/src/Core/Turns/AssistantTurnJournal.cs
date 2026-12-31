using Elsa.AI.Core.Audit;
using Elsa.AI.Core.Context;
using Elsa.AI.Core.Contributions;
using Elsa.AI.Core.Proposals;
using Elsa.AI.Core.Providers;
using Elsa.AI.Core.Sessions;
using Elsa.AI.Core.Tools;
using static Elsa.AI.Core.AssistantIds;

namespace Elsa.AI.Core.Turns;

/// <summary>
/// Writes what a turn observed and disclosed, and refuses to go on when the store did not retain it completely.
/// </summary>
internal sealed class AssistantTurnJournal(IAssistantSessionService sessions, IAssistantTurnStateStore stateStore, IAssistantAuditSink? auditSink = null)
{
    public async Task<AssistantError?> CheckpointAsync(string sessionId, AssistantMessage source, IReadOnlyList<AssistantToolResult> results,
        IReadOnlyList<AssistantDisclosureSnapshot> history, AssistantDisclosureCheckpoint checkpoint, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var fingerprint = AssistantDisclosureHistory.MessageFingerprint(string.Empty, source.Context, results, history);
        if (checkpoint.Fingerprint == fingerprint) return null;
        var error = await RecordAssistantAsync(sessionId, source, string.Empty, AssistantMessageStatus.Completed, results, history,
            cancellationToken, recorded =>
            {
                checkpoint.Fingerprint = recorded.DeliveryFingerprint;
                checkpoint.History = recorded.DisclosureHistory!;
            }, "checkpoint-disclosure");
        cancellationToken.ThrowIfCancellationRequested();
        return error;
    }

    public async Task RecordToolResultAsync(string sessionId, IReadOnlyCollection<AssistantContextAttachment> context, AssistantToolResult result)
    {
        var identity = result.Access?.InvocationId;
        if (string.IsNullOrWhiteSpace(identity))
            throw new AssistantContributionException("An observed tool outcome has no server preparation identity.");
        var fingerprint = AssistantInvocationIntegrity.Digest(result);
        var history = AssistantDisclosureHistory.Freeze([new AssistantDisclosureSnapshot(context, [result])]);
        var recorded = await sessions.AddMessageAsync(sessionId, new(AssistantMessageRole.Tool, ToolResultMessages.Serialize(result),
            AssistantMessageStatus.Completed, null, context.Select(x => x.Id).ToArray(), context)
        {
            RequestId = identity, DeliveryFingerprint = fingerprint,
            ToolResults = [result], HasDisclosureProvenance = true, DisclosureHistory = history
        }, CancellationToken.None);
        static string ContextDigest(IReadOnlyCollection<AssistantContextAttachment> values)
            => AssistantInvocationIntegrity.Digest(values.OrderBy(x => x.ContributorId, StringComparer.Ordinal).ThenBy(x => x.Id, StringComparer.Ordinal).ToArray());
        if (recorded.SessionId != sessionId || recorded.Role != AssistantMessageRole.Tool || !recorded.HasDisclosureProvenance
            || recorded.RequestId != identity || recorded.DeliveryFingerprint != fingerprint || recorded.ToolResults.Count != 1
            || AssistantInvocationIntegrity.Digest(recorded.ToolResults[0]) != fingerprint || ContextDigest(recorded.Context) != ContextDigest(context)
            || recorded.DisclosureHistory is null || AssistantInvocationIntegrity.Digest(recorded.DisclosureHistory) != AssistantInvocationIntegrity.Digest(history))
            throw new AssistantContributionException("The session store did not retain complete disclosure provenance for the observed outcome.");
    }

    public async Task<AssistantError?> RecordAssistantAsync(string sessionId, AssistantMessage source, string content,
        AssistantMessageStatus status, IReadOnlyList<AssistantToolResult> results, IReadOnlyList<AssistantDisclosureSnapshot> history,
        CancellationToken cancellationToken = default, Action<AssistantMessage>? verified = null, string operation = "record-assistant")
    {
        if (content.Length == 0 && history.Count == 0 && results.Count == 0) return null;
        try
        {
            var frozen = AssistantDisclosureHistory.Freeze(history);
            var fingerprint = AssistantDisclosureHistory.MessageFingerprint(content, source.Context, results, frozen);
            var recorded = await sessions.AddMessageAsync(sessionId, new(AssistantMessageRole.Assistant, content, status,
                null, source.ContextAttachmentIds, source.Context)
            {
                ToolResults = results.ToArray(), HasDisclosureProvenance = true, DisclosureHistory = frozen,
                DeliveryFingerprint = fingerprint
            }, cancellationToken);
            if (recorded.SessionId == sessionId && recorded.Role == AssistantMessageRole.Assistant && recorded.HasDisclosureProvenance
                && recorded.DisclosureHistory is not null && recorded.DeliveryFingerprint == fingerprint
                && AssistantDisclosureHistory.MessageFingerprint(recorded.Content, recorded.Context, recorded.ToolResults, recorded.DisclosureHistory) == fingerprint)
            {
                verified?.Invoke(recorded);
                return null;
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (AssistantContributionException) { throw; }
        catch (Exception cause)
        {
            throw new AssistantContributionException($"Assistant disclosure '{operation}' for session '{sessionId}' could not be recorded.", cause);
        }
        return new("assistant.history.provenance_unavailable", "The assistant transcript could not retain complete disclosure history. Its recorded effects remain unchanged; start a fresh supported session.", 503);
    }

    public async Task<AssistantError?> SavePauseAsync(string sessionId, string turnId, AssistantMessage source, AssistantActionProposal proposal,
        IReadOnlyList<AssistantTurnMessage> history, IReadOnlyCollection<AssistantContextAttachment> context, int step,
        IReadOnlyList<AssistantToolResult> results, IReadOnlyList<AssistantDisclosureSnapshot> disclosures)
    {
        try
        {
            var current = AssistantDisclosureHistory.Freeze([new AssistantDisclosureSnapshot(context, results)])[0];
            var state = new AssistantPausedTurn(sessionId, turnId, proposal.Id, proposal.PreparedInvocation?.ToolCallId ?? string.Empty,
                proposal.PreparedInvocation?.ToolName ?? proposal.CapabilityId, Array.AsReadOnly(history.ToArray()), step)
            {
                SourceMessageId = source.Id, Context = current.Context, Client = source.Client, DisclosureResults = current.ToolResults,
                DisclosureHistory = AssistantDisclosureHistory.Freeze(disclosures)
            };
            state = state with { DisclosureHistoryFingerprint = AssistantDisclosureHistory.PauseFingerprint(state) };
            // The pause is retained whatever happens to the turn's token; a cancelled turn still keeps its paused operation.
            await stateStore.SaveAsync(state, CancellationToken.None);
            var retained = await stateStore.FindAsync(sessionId, CancellationToken.None);
            if (retained is not null && AssistantDisclosureHistory.PauseHistoryMatches(retained)
                && AssistantInvocationIntegrity.Digest(retained) == AssistantInvocationIntegrity.Digest(state)) return null;
        }
        catch (AssistantContributionException) { throw; }
        catch (Exception cause)
        {
            throw new AssistantContributionException($"Assistant disclosure 'save-paused-turn' for session '{sessionId}' could not be retained.", cause);
        }
        return new("assistant.history.provenance_unavailable", "The paused transcript could not retain complete disclosure history. Its operation remains retained and cannot be replayed.", 503);
    }

    /// <summary>Records an explicit provider outcome on the turn's audit trail, correlated to the session and turn.</summary>
    public Task RecordNoticeAsync(string sessionId, string turnId, string providerId, AssistantProviderNotice notice)
        => auditSink?.EmitAsync(new(NewId(), AssistantAuditEventKind.ProviderDiagnostic, sessionId, null, notice.Label, DateTimeOffset.UtcNow,
            new Dictionary<string, string> { ["code"] = notice.Code, ["turnId"] = turnId, ["providerId"] = providerId }), CancellationToken.None) ?? Task.CompletedTask;
}
