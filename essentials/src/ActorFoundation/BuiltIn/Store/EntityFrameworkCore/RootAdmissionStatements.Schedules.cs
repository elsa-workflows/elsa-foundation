namespace Kernel.EntityFramework;

internal abstract partial class RootAdmissionStatements
{
    /// <summary>
    /// Pins the root source with the schedule inventory for the rest of the current transaction, locked for writing when
    /// <paramref name="writing"/> is set, and loads the issuer when writing or when <paramref name="loadIssuer"/> is set.
    /// </summary>
    internal abstract Task<RootSource> PinScheduleSourceAsync(KernelDb db, bool writing, CancellationToken token, bool loadIssuer = false);

    /// <summary>
    /// Claims the schedule <paramref name="key"/> and writes its root's birth and creator in one statement bound by
    /// <paramref name="bind"/>, returning the write's outcome and the root reference.
    /// </summary>
    internal abstract Task<(PostgresRootAdmission.ScheduleWrite Write, string Reference)> WriteScheduleCreatorAsync(KernelDb db,
        string tenant, ScheduleRootKey key, string actorType, StartSpec specification, RootSource pin,
        Func<FormattableString, FormattableString> bind, CancellationToken token);

    /// <summary>Checks that the schedule inventory table has the definition this store installs.</summary>
    internal abstract Task CheckScheduleInventoryAsync(KernelDb db, CancellationToken token);

    /// <summary>Locks the schedule owner mode for the rest of the current transaction.</summary>
    internal abstract Task LockOwnerModeSourcesAsync(KernelDb db, CancellationToken token);

    /// <summary>Binds a schedule owner mode statement to the pinned <paramref name="pin"/>.</summary>
    internal abstract FormattableString BindOwnerModeSource(FormattableString sql, RootSource pin);

    /// <summary>Binds a schedule inventory statement to the pinned <paramref name="pin"/>.</summary>
    internal abstract FormattableString BindScheduleRootSource(FormattableString sql, RootSource pin);
}
