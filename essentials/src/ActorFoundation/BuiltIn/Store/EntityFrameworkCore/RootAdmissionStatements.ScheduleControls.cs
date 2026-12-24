namespace Kernel.EntityFramework;

internal abstract partial class RootAdmissionStatements
{
    /// <summary>Serializes schedule controls on <paramref name="lockIdentity"/> until the current transaction ends.</summary>
    internal abstract Task LockScheduleControlAsync(KernelDb db, string lockIdentity, CancellationToken token);

    /// <summary>
    /// Enqueues a schedule control <paramref name="envelope"/> to the exact schedule root <paramref name="reference"/>, returning the number of enqueued rows.
    /// </summary>
    internal abstract Task<int> EnqueueScheduleControlAsync(KernelDb db, string tenant, ScheduleControlIntent intent, string actorType,
        string reference, (string Id, string Header, string? Payload, string Kind) envelope,
        CancellationToken token);

    /// <summary>
    /// Writes a scheduled workflow's birth, creator and lineage in one statement.
    /// </summary>
    internal abstract Task<RootStartWrite> WriteScheduledBirthAsync(KernelDb db, string tenant,
        ScheduledWorkflowBirth birth, string header, string? payload, CancellationToken token);
}
