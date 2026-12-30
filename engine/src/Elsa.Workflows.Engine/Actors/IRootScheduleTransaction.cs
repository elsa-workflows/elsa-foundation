using Elsa.Actors.Admissions;
namespace Elsa.Workflows.Engine.Actors;

/// <summary>A schedule root as stored, with the birth its reference names.</summary>
internal sealed record StoredScheduleRoot(string Key, string Definition, string Reference, string ActorType,
    string? BirthTenant, string? BirthActor, int? BirthPartition, long? BirthCreation, string? BirthCreator);

/// <summary>The birth of a workflow that a schedule started, as stored.</summary>
/// <param name="HasLineage">Whether the workflow is recorded as the root of its own lineage.</param>
/// <param name="Retired">Whether the workflow and all of its descendants are retired. False when the caller did not ask.</param>
internal sealed record StoredWorkflowBirth(string Tenant, string Actor, int Partition, long Creation, string Creator,
    string Fingerprint, bool HasLineage, bool Retired);

/// <summary>The last control applied to a schedule key.</summary>
internal sealed record ScheduleControlMark(string Tenant, string Key, string Definition, string ActorType, long Revision,
    string Kind, string Fingerprint, string? Reference);

/// <summary>
/// One open transaction on the schedules of a store. In a write transaction, a read after <see cref="LockControlAsync"/> or after
/// <see cref="TryCreateScheduledWorkflowAsync"/> returned false sees what others committed before that call returned.
/// </summary>
internal interface IRootScheduleTransaction : IStoreHeadTransaction
{
    /// <summary>Checks that the store is bound to this schedule actor type, and keeps that binding until the transaction ends.</summary>
    Task RequireOwnerAsync(string scheduleActorType, CancellationToken token);

    /// <summary>The schedule root of the key, or null.</summary>
    Task<StoredScheduleRoot?> FindScheduleAsync(string tenant, string key, CancellationToken token);

    /// <summary>Writes the schedule root of a locked key, with its birth and first message.</summary>
    Task CreateScheduleAsync(string tenant, ScheduleRootKey key, string scheduleActorType, RootCreation root, CancellationToken token);

    /// <summary>The birth with this reference, or null.</summary>
    Task<StoredWorkflowBirth?> FindBirthAsync(string reference, bool confirmRetirement, CancellationToken token);

    /// <summary>
    /// Writes a workflow's birth, lineage and first message. False, with nothing written, when the birth already exists. Throws
    /// <see cref="Elsa.Actors.Durable.RootAdmissionRefused"/> when another workflow holds its exclusive key.
    /// </summary>
    Task<bool> TryCreateScheduledWorkflowAsync(string tenant, RootCreation workflow, CancellationToken token);

    /// <summary>Makes other controls of the same key wait until this transaction ends, also when the key has no row yet.</summary>
    Task LockControlAsync(string tenant, string key, CancellationToken token);

    /// <summary>The last control applied to the key, or null.</summary>
    Task<ScheduleControlMark?> ReadControlAsync(string tenant, string key, CancellationToken token);

    /// <summary>Makes <paramref name="next"/> the last control of the locked key.</summary>
    Task WriteControlAsync(ScheduleControlMark next, CancellationToken token);

    /// <summary>Puts a control message in the schedule root's inbox and keeps its receipt for <paramref name="keepFor"/> on the store's clock.</summary>
    Task EnqueueControlAsync(StoredScheduleRoot root, ScheduleControlMessage message, TimeSpan keepFor, CancellationToken token);
}

/// <summary>An encoded control message, ready for an inbox row.</summary>
internal sealed record ScheduleControlMessage(string Id, string Header, string? Payload, string Kind);
