using Elsa.Workflows.Engine.Contracts;

namespace Elsa.Workflows.Engine.Actors;

/// <summary>The durable publication that an installed host can transfer to standalone Event ingress.</summary>
/// <remarks><c>EventName</c> is the exact actor correlation key within the bound tenant.</remarks>
public sealed record AuthoredStandaloneEvent
{
    /// <summary>For storage providers: one pending row.</summary>
    public AuthoredStandaloneEvent(string occurrence, ActorRef publisher, string eventName, string? payload,
        long committedAt, string transferFingerprint) =>
        (Occurrence, Publisher, EventName, Payload, CommittedAt, TransferFingerprint) =
        (occurrence, publisher, eventName, payload, committedAt, transferFingerprint);

    public string Occurrence { get; }
    public ActorRef Publisher { get; }
    public string EventName { get; }
    public string? Payload { get; }
    public long CommittedAt { get; }
    public string TransferFingerprint { get; }
    public AuthoredStandaloneEventCursor Cursor => new(CommittedAt, Occurrence);
}

/// <summary>A position for one ordered pass over pending standalone Event transfers.</summary>
public sealed class AuthoredStandaloneEventCursor
{
    /// <summary>For storage providers: the position after one row.</summary>
    public AuthoredStandaloneEventCursor(long committedAt, string occurrence) =>
        (CommittedAt, Occurrence) = (committedAt, occurrence);

    public long CommittedAt { get; }
    public string Occurrence { get; }
}

/// <summary>A host-bound, at-least-once transfer edge. Acknowledge only after durable destination acceptance.</summary>
public interface IAuthoredStandaloneEventOutbox
{
    /// <summary>Returns one bounded page. A new pass starts at a null cursor and includes any unacknowledged rows.</summary>
    ValueTask<IReadOnlyList<AuthoredStandaloneEvent>> ReadAsync(AuthoredStandaloneEventCursor? after = null,
        CancellationToken cancellationToken = default);

    /// <summary>Removes an exact pending row. False also covers a duplicate acknowledgement.</summary>
    ValueTask<bool> AcknowledgeAsync(string occurrence, string transferFingerprint, CancellationToken cancellationToken = default);
}
