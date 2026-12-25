namespace Elsa.Weaver.Core.Storage;

/// <summary>Preview: the result of a record store operation.</summary>
public sealed record WeaverSessionRecordResult(WeaverSessionRecordOutcome Outcome)
{
    /// <summary>The fence the caller now owns, after a successful create or ownership acquisition.</summary>
    public WeaverSessionFence? Fence { get; init; }
    /// <summary>When the caller's lease lapses after a successful operation, in the store's time.</summary>
    public DateTimeOffset? LeaseExpiresAt { get; init; }
    /// <summary>The recorded values of the keys that refused a write.</summary>
    public IReadOnlyList<WeaverSessionUniqueKey> ConflictingKeys { get; init; } = [];

    public bool Succeeded => Outcome == WeaverSessionRecordOutcome.Succeeded;
}

/// <summary>Preview: the disposition of a record store operation.</summary>
public enum WeaverSessionRecordOutcome
{
    /// <summary>The operation took effect.</summary>
    Succeeded,
    /// <summary>The store has no such session. Nothing changed.</summary>
    NotFound,
    /// <summary>A session with this identity is already recorded. Nothing changed.</summary>
    AlreadyExists,
    /// <summary>Another owner holds a live lease. Nothing changed; the caller may retry later.</summary>
    OwnedElsewhere,
    /// <summary>The write's owner or fence is no longer current. Nothing changed.</summary>
    OwnershipLost,
    /// <summary>A key is already recorded with a different value. Nothing changed; <see cref="WeaverSessionRecordResult.ConflictingKeys"/> holds the recorded values.</summary>
    KeyConflict,
    /// <summary>A proposal record changed since its writer read it (<see cref="WeaverProposalRecord.Version"/>). Nothing changed.</summary>
    VersionConflict
}
