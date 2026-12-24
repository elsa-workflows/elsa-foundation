namespace Kernel.EntityFramework;

internal abstract partial class RootAdmissionStatements
{
    /// <summary>
    /// Claims the schedule <paramref name="key"/> and writes its root's birth and creator in one statement,
    /// returning the write's outcome and the root reference.
    /// </summary>
    internal abstract Task<(RootStartWrite Write, string Reference)> WriteScheduleCreatorAsync(KernelDb db,
        string tenant, ScheduleRootKey key, string actorType, StartSpec specification, RootIssuer issuer, CancellationToken token);
}
