using Elsa.AI.Core.Audit;
using Elsa.AI.Core.Context;
using Elsa.AI.Core.Sessions;

namespace Elsa.AI.Core.Storage;

/// <summary>
/// Preview: one transition of a session aggregate, written atomically under <see cref="Fence"/>. Every member is
/// optional: messages and proposals are upserted by identity, context is appended by attachment identity, and keys
/// are inserted all or nothing together with everything else.
/// </summary>
public sealed record AssistantSessionRecordWrite(string SessionId, AssistantSessionFence Fence)
{
    /// <summary>The session's new state, or null to keep it.</summary>
    public AssistantSession? Session { get; init; }
    /// <summary>Messages to insert or replace by identity.</summary>
    public IReadOnlyList<AssistantMessageRecord> Messages { get; init; } = [];
    /// <summary>
    /// Snapshots the written messages or paused turn reference for the first time. A digest already recorded keeps its
    /// recorded text; every digest a recorded message or paused turn references is recorded.
    /// </summary>
    public IReadOnlyList<AssistantDisclosureSnapshotRecord> Snapshots { get; init; } = [];
    /// <summary>Context attachments to append; an attachment identity already recorded is kept unchanged.</summary>
    public IReadOnlyList<AssistantContextAttachment> Context { get; init; } = [];
    /// <summary>The paused turn to record, or null to keep the recorded one (see <see cref="RemovePausedTurn"/>).</summary>
    public AssistantPausedTurnRecord? PausedTurn { get; init; }
    /// <summary>Removes the recorded paused turn. Ignored when <see cref="PausedTurn"/> is set.</summary>
    public bool RemovePausedTurn { get; init; }
    /// <summary>Proposal records to insert or replace by proposal identity.</summary>
    public IReadOnlyList<AssistantProposalRecord> Proposals { get; init; } = [];
    /// <summary>Keys to insert. A key already recorded with the same value is kept; a different value refuses the whole write.</summary>
    public IReadOnlyList<AssistantSessionUniqueKey> Keys { get; init; } = [];
    /// <summary>The audit records the aggregate owes (<see cref="AssistantSessionRecord.PendingAudits"/>), or null to keep them; empty clears them.</summary>
    public IReadOnlyList<AssistantAuditEvent>? PendingAudits { get; init; }
}

/// <summary>Preview: one process's ownership of a session aggregate. Every guarded record write names it.</summary>
/// <param name="OwnerToken">The owning process's opaque token.</param>
/// <param name="Fence">Increases monotonically on every takeover; a write under an older fence is refused.</param>
public sealed record AssistantSessionFence(string OwnerToken, long Fence);

/// <summary>Preview: one unique duplicate-detection key of a session aggregate and the value it maps to.</summary>
public sealed record AssistantSessionUniqueKey(string Kind, string Key, string Value);

/// <summary>Preview: the kinds of duplicate-detection keys recorded with a session aggregate.</summary>
public static class AssistantSessionKeyKinds
{
    /// <summary>A tool call (session, turn and call identity); the value is the proposal id.</summary>
    public const string Call = "call";
    /// <summary>A prepared invocation identity; the value is the proposal id.</summary>
    public const string Invocation = "invocation";
    /// <summary>The one mutation a turn may acquire; the value is the call key.</summary>
    public const string TurnMutation = "turn-mutation";
    /// <summary>The input digest of a tool call; the value is the digest.</summary>
    public const string CallInput = "call-input";
}
