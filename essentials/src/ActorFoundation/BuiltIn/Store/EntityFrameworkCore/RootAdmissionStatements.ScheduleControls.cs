namespace Kernel.EntityFramework;

internal abstract partial class RootAdmissionStatements
{
    /// <summary>Locks the schedule controls for writing for the rest of the current transaction.</summary>
    internal abstract Task LockScheduleControlSourcesAsync(KernelDb db, CancellationToken token);

    /// <summary>Checks that the schedule controls table has the definition this store installs.</summary>
    internal abstract Task CheckScheduleControlsAsync(KernelDb db, CancellationToken token);

    /// <summary>Serializes schedule controls on <paramref name="lockIdentity"/> until the current transaction ends.</summary>
    internal abstract Task LockScheduleControlAsync(KernelDb db, string lockIdentity, CancellationToken token);

    /// <summary>
    /// Enqueues a schedule control <paramref name="envelope"/> to the exact schedule root <paramref name="reference"/> in one statement
    /// bound by <paramref name="bind"/>, returning the number of enqueued rows.
    /// </summary>
    internal abstract Task<int> EnqueueScheduleControlAsync(KernelDb db, string tenant, ScheduleControlIntent intent, string actorType,
        string reference, (string Id, string Header, string? Payload, string Kind) envelope, Func<FormattableString, FormattableString> bind,
        CancellationToken token);

    /// <summary>Binds a schedule control statement to the pinned <paramref name="pin"/>.</summary>
    internal abstract FormattableString BindScheduleControlSource(FormattableString sql, RootSource pin);

    /// <summary>
    /// Writes a scheduled workflow's birth, creator and, where the profile keeps it, lineage in one statement bound by
    /// <paramref name="bind"/>.
    /// </summary>
    internal abstract Task<PostgresRootAdmission.ScheduleWrite> WriteScheduledBirthAsync(KernelDb db, string tenant,
        ScheduledWorkflowBirth birth, string header, string? payload, Func<FormattableString, FormattableString> bind, CancellationToken token);

    /// <summary>
    /// Binds a schedule occurrence statement to the pinned <paramref name="pin"/>, with the lineage table when <paramref name="lineage"/>
    /// is set and the retirement tables when <paramref name="retirement"/> is set.
    /// </summary>
    internal abstract FormattableString BindOccurrenceRootSource(FormattableString query, RootSource pin, bool lineage, bool retirement = false);
}
