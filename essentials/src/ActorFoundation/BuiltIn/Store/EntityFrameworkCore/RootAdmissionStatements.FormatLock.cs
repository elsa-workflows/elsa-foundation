using Kernel.Foundation.Hosting;
namespace Kernel.EntityFramework;

internal abstract partial class RootAdmissionStatements
{
    /// <summary>
    /// Locks the store's format for the rest of the current transaction and refuses a store of another format.
    /// <paramref name="genericPlans"/> asks for generic plans.
    /// </summary>
    internal abstract Task LockFormatAsync(KernelDb db, CancellationToken token, bool genericPlans = false);

    /// <summary>Locks the store's format, like <see cref="LockFormatAsync"/>, and reads the issuer in the same round trip.</summary>
    internal abstract Task<RootIssuer> LockFormatAndReadIssuerAsync(KernelDb db, CancellationToken token);

    /// <summary>
    /// Locks the store's format and reads the first-generation bindings of <paramref name="actors"/> and
    /// <paramref name="references"/> in <paramref name="partition"/>. With <paramref name="checkedFences"/> it also locks those
    /// unchanged fences and returns the database time, or null when one changed.
    /// </summary>
    internal abstract Task<(IReadOnlyList<EfStore.WorkerRoot> Roots, long? FenceTime)> ReadMarkBindingsAsync(KernelDb db, int? partition,
        string[] actors, string[] references, IReadOnlyList<PartitionFence>? checkedFences, CancellationToken token);
}
