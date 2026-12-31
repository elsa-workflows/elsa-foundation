using Elsa.Actors.Admissions;
using Elsa.Workflows.Engine.Core;

namespace Elsa.Workflows.Engine.Actors;

/// <summary>Names one value that an activity execution of a workflow recorded.</summary>
internal sealed record RecordedValueKey(string Tenant, string Reference, string ActivityExecution, long Revision, int Ordinal);

/// <param name="Payload">Null unless the status is <see cref="ActorRecordedValueStatus.Recorded"/>.</param>
internal sealed record StoredRecordedValue(ActorRecordedValueStatus Status, long? ExpiresAt, byte[]? Payload);

/// <summary>One open transaction on the values that workflows recorded.</summary>
internal interface IRecordedValueTransaction : IStoreHeadTransaction
{
    /// <summary>The value, which stays as it is until the transaction ends, or null.</summary>
    Task<StoredRecordedValue?> HoldRecordedValueAsync(RecordedValueKey key, CancellationToken token);

    /// <summary>Keeps a record of who read the held value.</summary>
    Task AddRecordedValueReadAsync(RecordedValueKey key, string subject, string correlation, long at, CancellationToken token);

    /// <summary>
    /// Removes the payload of the value, which is <see cref="ActorRecordedValueStatus.Erased"/> from then on. A value that has no payload any more
    /// stays as it is. False when there is no such value.
    /// </summary>
    Task<bool> EraseRecordedValueAsync(RecordedValueKey key, CancellationToken token);

    /// <summary>
    /// Removes the payloads of at most <paramref name="limit"/> of the tenant's values whose time is over at <paramref name="now"/>, and returns how
    /// many. They are <see cref="ActorRecordedValueStatus.Expired"/> from then on. It leaves out a value that another transaction holds.
    /// </summary>
    Task<int> ExpireRecordedValuesAsync(string tenant, long now, int limit, CancellationToken token);
}
