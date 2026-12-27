using Elsa.Actors.Core;

namespace Elsa.Workflows.Engine.Contracts;

/// <summary>What a recorded value was to the activity execution that produced it.</summary>
public enum ActorRecordedValueKind { Input, Output, Variable }

/// <summary>Whether a recorded value can be read, and otherwise why it cannot.</summary>
public enum ActorRecordedValueStatus
{
    /// <summary>The complete value is stored.</summary>
    Recorded,

    /// <summary>The value did not fit in what the host lets one turn or one run record.</summary>
    TooLarge,

    /// <summary>The value is a secret, is marked sensitive, was computed from one that is, or is kept outside the database.</summary>
    Withheld,

    Expired,
    Erased
}

/// <summary>A value that a turn records with its commit.</summary>
/// <param name="Key">The key its declaration gives the input, output or variable.</param>
/// <param name="Size">The length of the value as JSON, also when it is too large to store; zero for a withheld value.</param>
/// <param name="Payload">The value as JSON; null unless <paramref name="Status"/> is <see cref="ActorRecordedValueStatus.Recorded"/>.</param>
/// <param name="RetentionMilliseconds">How long the payload is kept, or null to keep it as long as its actor.</param>
public sealed record ActorValueRecord(ActorRecordedValueKind Kind, string Key, string ActivityExecution, ActorRecordedValueStatus Status,
    int Size, byte[]? Payload, long? RetentionMilliseconds)
{
    /// <summary>The most payload bytes one turn may record.</summary>
    public const int MaximumTurnBytes = 16 * 1024 * 1024;
}

/// <summary>A committed value record without its payload. Revision and ordinal identify it and give the order within its actor.</summary>
public sealed record ActorRecordedValue(long Revision, int Ordinal, ActorRecordedValueKind Kind, string Key, string ActivityExecution,
    long RecordedAt, ActorRecordedValueStatus Status, int Size);

/// <summary>One audited payload read. The payload is present exactly when the status is <see cref="ActorRecordedValueStatus.Recorded"/>.</summary>
public sealed record ActorRecordedValuePayload(ActorRecordedValueStatus Status, byte[]? Payload);

/// <summary>Reads, erases and expires the values that turns recorded.</summary>
public interface IActorRecordedValues
{
    /// <summary>The values that one activity execution recorded, oldest first.</summary>
    ValueTask<IReadOnlyList<ActorRecordedValue>> ListRecordedValuesAsync(BoundScope scope, ActorRef actor, string activityExecution,
        CancellationToken token = default);

    /// <summary>Reads one payload and records who read it, or returns null when the activity execution has no such record.</summary>
    ValueTask<ActorRecordedValuePayload?> ReadRecordedValueAsync(BoundScope scope, ActorRef actor, string activityExecution, long revision,
        int ordinal, string subject, string correlation, CancellationToken token = default);

    /// <summary>Removes one payload and keeps its record. Returns whether the activity execution has the record.</summary>
    ValueTask<bool> EraseRecordedValueAsync(BoundScope scope, ActorRef actor, string activityExecution, long revision, int ordinal,
        CancellationToken token = default);

    /// <summary>Removes one batch of payloads whose retention has passed and returns how many it removed.</summary>
    ValueTask<int> ExpireRecordedValuesAsync(BoundScope scope, CancellationToken token = default);
}
