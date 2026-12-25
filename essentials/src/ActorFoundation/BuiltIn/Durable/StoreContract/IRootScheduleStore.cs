namespace Kernel.Foundation.Hosting;

/// <summary>The secret and the partition count from which a store derives the references of its generated roots.</summary>
internal sealed record RootIssuer(byte[] Key, int PartitionCount);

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
/// Schedules in one engine store. <see cref="RootSchedules"/> holds the rules; a store supplies a transaction and its rows. An
/// exception rolls the transaction back.
/// </summary>
internal interface IRootScheduleStore
{
    /// <summary>Runs <paramref name="work"/> in a transaction that does not write.</summary>
    Task<T> ReadAsync<T>(Func<IRootScheduleTransaction, CancellationToken, Task<T>> work, CancellationToken token);

    /// <summary>Runs <paramref name="work"/> in one transaction and commits it.</summary>
    Task<T> WriteAsync<T>(Func<IRootScheduleTransaction, CancellationToken, Task<T>> work, CancellationToken token);
}

/// <summary>
/// One open transaction on the schedules of a store. In a write transaction, a read after <see cref="LockControlAsync"/> or after a
/// <c>TryCreate</c> that returned false sees what others committed before that call returned. A store that reads one snapshot per
/// transaction must run the work again on a new snapshot instead.
/// </summary>
internal interface IRootScheduleTransaction
{
    /// <summary>Checks that the store is bound to this schedule actor type, and keeps that binding until the transaction ends.</summary>
    Task RequireOwnerAsync(string scheduleActorType, CancellationToken token);

    Task<RootIssuer> ReadIssuerAsync(CancellationToken token);

    /// <summary>The schedule root of the key, or null.</summary>
    Task<StoredScheduleRoot?> FindRootAsync(string tenant, string key, CancellationToken token);

    /// <summary>Writes a schedule root with its birth and first message. False, with nothing written, when the key already has a root.</summary>
    Task<bool> TryCreateRootAsync(string tenant, ScheduleRootKey key, string scheduleActorType, RootCreation root, CancellationToken token);

    /// <summary>The birth with this reference, or null.</summary>
    Task<StoredWorkflowBirth?> FindBirthAsync(string reference, bool confirmRetirement, CancellationToken token);

    /// <summary>
    /// Writes a workflow's birth, lineage and first message. False, with nothing written, when the birth already exists. Throws
    /// <see cref="Kernel.Durable.RootAdmissionRefused"/> when another workflow holds its exclusive key.
    /// </summary>
    Task<bool> TryCreateWorkflowAsync(string tenant, RootCreation workflow, CancellationToken token);

    /// <summary>Makes other controls of the same key wait until this transaction ends, also when the key has no row yet.</summary>
    Task LockControlAsync(string tenant, string key, CancellationToken token);

    /// <summary>The last control applied to the key, or null.</summary>
    Task<ScheduleControlMark?> ReadControlAsync(string tenant, string key, CancellationToken token);

    /// <summary>Replaces <paramref name="prior"/> with <paramref name="next"/>. False when the stored control is no longer <paramref name="prior"/>.</summary>
    Task<bool> TryWriteControlAsync(ScheduleControlMark next, ScheduleControlMark? prior, CancellationToken token);

    /// <summary>Puts a control message in the schedule root's inbox and keeps its receipt for <paramref name="keepFor"/> on the store's clock.</summary>
    Task EnqueueControlAsync(StoredScheduleRoot root, ScheduleControlMessage message, TimeSpan keepFor, CancellationToken token);
}

/// <summary>An encoded control message, ready for an inbox row.</summary>
internal sealed record ScheduleControlMessage(string Id, string Header, string? Payload, string Kind);
