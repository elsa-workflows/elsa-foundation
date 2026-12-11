namespace Kernel.Foundation.Contracts;

/// <summary>One assignment observed by the model. A null byte array denotes budget omission.</summary>
public sealed record ActorAssignmentCapture(string Declaration, string ActivityExecution, long RetentionMilliseconds, byte[]? Payload)
{
    /// <summary>Upper bound for all assignment JSON bytes in one turn, independent of the checkpoint bound.</summary>
    public const int MaximumTurnBytes = 64 * 1024;

    /// <summary>Maximum configured retention for historical copies.</summary>
    public const long MaximumRetentionMilliseconds = 365L * 24 * 60 * 60 * 1000;
}

/// <summary>Payload availability for a retained occurrence.</summary>
public enum ActorAssignmentDisposition { Captured, Omitted, Expired, Erased }

/// <summary>Metadata for one occurrence, ordered by committed revision and ordinal within that revision.</summary>
public sealed record ActorAssignmentOccurrence(long Revision, int Ordinal, string Declaration, string ActivityExecution,
    long RecordedAt, ActorAssignmentDisposition Disposition);

/// <summary>A read from the audited payload path. Bytes are present even when the JSON value is null.</summary>
public sealed record ActorAssignmentPayload(ActorAssignmentDisposition Disposition, byte[]? Payload);

/// <summary>Optional shipped store operations for independently retained assignment payloads.</summary>
public interface IActorAssignmentCapture
{
    /// <summary>Whether this installed provider profile supports assignment history.</summary>
    bool SupportsAssignmentCapture { get; }

    ValueTask<IReadOnlyList<ActorAssignmentOccurrence>> ListAssignmentsAsync(BoundScope scope, ActorRef actor,
        long afterRevision, int afterOrdinal, int limit, CancellationToken token = default);

    ValueTask<ActorAssignmentPayload?> ReadAssignmentAsync(BoundScope scope, ActorRef actor, long revision,
        int ordinal, string subject, string correlation, CancellationToken token = default);

    ValueTask<bool> EraseAssignmentAsync(BoundScope scope, ActorRef actor, long revision, int ordinal,
        CancellationToken token = default);

    ValueTask<int> ExpireAssignmentsAsync(BoundScope scope, CancellationToken token = default);
}
