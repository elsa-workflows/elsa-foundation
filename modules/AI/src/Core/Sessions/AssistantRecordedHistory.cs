using Elsa.AI.Core.Context;
using Elsa.AI.Core.Storage;
using Elsa.AI.Core.Tools;
using Elsa.AI.Core.Turns;

namespace Elsa.AI.Core.Sessions;

/// <summary>
/// A session's recorded histories rebuilt from their digest references (research R3): every snapshot's text still
/// digests to its recorded digest and reads back to the same snapshot; every message history matches its recorded
/// fingerprint; every assistant message and the paused turn still match their delivery and pause fingerprints. Any
/// mismatch makes the session unavailable (FR-018).
/// </summary>
internal sealed record AssistantRecordedHistory(IReadOnlyList<AssistantMessage> Messages, AssistantPausedTurn? PausedTurn,
    IReadOnlyDictionary<string, AssistantDisclosureSnapshot> Snapshots)
{
    public static AssistantRecordedHistory Rebuild(AssistantSessionRecord record)
    {
        var sessionId = record.Session.Id;
        var snapshots = new Dictionary<string, AssistantDisclosureSnapshot>(StringComparer.Ordinal);
        foreach (var recorded in record.Snapshots)
            snapshots[recorded.Digest] = AssistantDisclosureHistory.Rebuild(recorded)
                ?? throw new AssistantSessionUnavailableException(sessionId, "snapshot_digest_mismatch");

        IReadOnlyList<AssistantDisclosureSnapshot>? History(IReadOnlyList<string>? digests)
            => digests is null ? null : Array.AsReadOnly(digests.Select(digest => snapshots.GetValueOrDefault(digest)
                ?? throw new AssistantSessionUnavailableException(sessionId, "snapshot_missing")).ToArray());

        var messages = record.Messages.Select(recorded =>
        {
            var message = recorded.Message;
            // A recorded history fingerprint without the history it fingerprints is missing state, never an empty history.
            if (recorded.DisclosureDigests is null && recorded.DisclosureHistoryFingerprint is not null)
                throw new AssistantSessionUnavailableException(sessionId, "history_missing");
            if (History(recorded.DisclosureDigests) is { } history)
            {
                if (recorded.DisclosureHistoryFingerprint is not { } fingerprint || AssistantInvocationIntegrity.Digest(history) != fingerprint)
                    throw new AssistantSessionUnavailableException(sessionId, "history_fingerprint_mismatch");
                message = message with { DisclosureHistory = history };
            }
            if (message.Role == AssistantMessageRole.Assistant && message.DisclosureHistory is not null && !AssistantDisclosureHistory.AssistantHistoryMatches(message))
                throw new AssistantSessionUnavailableException(sessionId, "assistant_history_mismatch");
            return message;
        }).ToArray();
        // A pause fingerprint is always recorded with the history it covers.
        if (record.PausedTurn is { DisclosureDigests: null } missing && missing.Turn.DisclosureHistoryFingerprint is not null)
            throw new AssistantSessionUnavailableException(sessionId, "history_missing");
        var paused = record.PausedTurn is { } pause && History(pause.DisclosureDigests) is { } pausedHistory
            ? pause.Turn with { DisclosureHistory = pausedHistory }
            : record.PausedTurn?.Turn;
        if (paused?.DisclosureHistory is not null && !AssistantDisclosureHistory.PauseHistoryMatches(paused))
            throw new AssistantSessionUnavailableException(sessionId, "pause_history_mismatch");
        return new(messages, paused, snapshots);
    }

    /// <summary>A message as the record store holds it: its disclosure history becomes ordered digests plus their fingerprint.</summary>
    public static AssistantMessageRecord ToRecord(AssistantMessage message) => message.DisclosureHistory is not { } history
        ? new(message)
        : new(message with { DisclosureHistory = null })
        {
            DisclosureDigests = history.Select(AssistantDisclosureHistory.Identity).ToArray(),
            DisclosureHistoryFingerprint = AssistantInvocationIntegrity.Digest(history)
        };

    /// <summary>The paused turn as the record store holds it; its pause fingerprint is kept verbatim.</summary>
    public static AssistantPausedTurnRecord ToRecord(AssistantPausedTurn turn) => turn.DisclosureHistory is not { } history
        ? new(turn)
        : new(turn with { DisclosureHistory = null }) { DisclosureDigests = history.Select(AssistantDisclosureHistory.Identity).ToArray() };
}
