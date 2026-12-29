using Elsa.AI.Core.Audit;
using Elsa.AI.Core.Context;
using Elsa.AI.Core.Proposals;
using Elsa.AI.Core.Sessions;
using Elsa.AI.Core.Tools;
using Elsa.AI.Core.Turns;

namespace Elsa.AI.Core.Storage;

/// <summary>Preview: one session aggregate as the record store holds it.</summary>
/// <remarks>Claims, gates, monitors and the turn registry are process-local and never recorded; they are rebuilt from these facts.</remarks>
public sealed record AssistantSessionRecord(AssistantSession Session)
{
    /// <summary>The messages in insertion order.</summary>
    public IReadOnlyList<AssistantMessageRecord> Messages { get; init; } = [];
    /// <summary>The session's distinct disclosure snapshots in first-recorded order, each referenced by digest.</summary>
    public IReadOnlyList<AssistantDisclosureSnapshotRecord> Snapshots { get; init; } = [];
    /// <summary>The retained session context, unique by attachment identity, in insertion order.</summary>
    public IReadOnlyList<AssistantContextAttachment> Context { get; init; } = [];
    /// <summary>The paused turn, if any. Its presence is the durable fact behind the Pause claim.</summary>
    public AssistantPausedTurnRecord? PausedTurn { get; init; }
    /// <summary>The session's proposals in insertion order.</summary>
    public IReadOnlyList<AssistantProposalRecord> Proposals { get; init; } = [];
    /// <summary>The recorded duplicate-detection keys.</summary>
    public IReadOnlyList<AssistantSessionUniqueKey> Keys { get; init; } = [];
    /// <summary>
    /// Audit records a recorded recovery settlement still owes: written with the settlement and cleared once emitted, so a
    /// process that stops between the two emits them at the session's next hydration instead of losing them.
    /// </summary>
    public IReadOnlyList<AssistantAuditEvent> PendingAudits { get; init; } = [];
    /// <summary>The current owner, or null when no process owns the aggregate.</summary>
    public AssistantSessionFence? Owner { get; init; }
    /// <summary>When the current owner's lease lapses, in the store's time.</summary>
    public DateTimeOffset? LeaseExpiresAt { get; init; }
    /// <summary>The optimistic concurrency token; it changes on every write.</summary>
    public long Version { get; init; }
}

/// <summary>
/// Preview: a message as the record store holds it. Its cumulative disclosure history is not stored inline:
/// <see cref="AssistantMessage.DisclosureHistory"/> is null here and <see cref="DisclosureDigests"/> lists the same snapshots,
/// in order, by digest. Every other member, including <see cref="AssistantMessage.DeliveryFingerprint"/>, is stored verbatim.
/// </summary>
public sealed record AssistantMessageRecord(AssistantMessage Message)
{
    /// <summary>The message's disclosure history as ordered snapshot digests, or null when the message has none.</summary>
    public IReadOnlyList<string>? DisclosureDigests { get; init; }
    /// <summary>The digest of the complete ordered history, recorded with it and re-verified when the session is hydrated.</summary>
    public string? DisclosureHistoryFingerprint { get; init; }
}

/// <summary>
/// Preview: the paused turn as the record store holds it. <see cref="AssistantPausedTurn.DisclosureHistory"/> is null here and
/// <see cref="DisclosureDigests"/> lists the same snapshots in order; the pause fingerprint
/// (<see cref="AssistantPausedTurn.DisclosureHistoryFingerprint"/>) is stored verbatim.
/// </summary>
public sealed record AssistantPausedTurnRecord(AssistantPausedTurn Turn)
{
    /// <summary>The paused turn's disclosure history as ordered snapshot digests, or null when it has none.</summary>
    public IReadOnlyList<string>? DisclosureDigests { get; init; }
}

/// <summary>Preview: a proposal with its retained execution outcome, result and accepted acknowledgement.</summary>
public sealed record AssistantProposalRecord(AssistantActionProposal Proposal)
{
    /// <summary>The retained execution outcome, written together with the proposal status.</summary>
    public AssistantResult<AssistantProposalExecutionResult>? Execution { get; init; }
    /// <summary>The retained tool result or lifecycle envelope.</summary>
    public AssistantToolResult? Result { get; init; }
    /// <summary>The digest of the accepted client acknowledgement; a different later acknowledgement is a conflict.</summary>
    public string? AcknowledgementDigest { get; init; }
    /// <summary>
    /// The record's version. A load returns the recorded version (1 after the first record). A write names the version
    /// its writer read, 0 for a new proposal: the store refuses the write with
    /// <see cref="AssistantSessionRecordOutcome.VersionConflict"/> when the recorded version differs, and otherwise records
    /// the next version. A transition therefore applies only to the state it was decided on.
    /// </summary>
    public long Version { get; init; }
}

/// <summary>
/// Preview: one distinct disclosure snapshot of a session, recorded once and referenced by its digest. The owner computes
/// both: <see cref="Canonical"/> is the canonical JSON text (sorted keys, raw scalars) the digest was taken over, and a
/// store keeps it byte-identical, so a recorded fingerprint stays verifiable after any number of restarts.
/// </summary>
/// <param name="Digest">The lowercase JsonHashInput digest of the JSON value in <see cref="Canonical"/>.</param>
public sealed record AssistantDisclosureSnapshotRecord(string Digest, string Canonical)
{
    /// <summary>The snapshot's recorded size in bytes; it counts toward the session's disclosure size limit.</summary>
    public long Size => System.Text.Encoding.UTF8.GetByteCount(Canonical);
}
