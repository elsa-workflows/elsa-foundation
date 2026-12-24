namespace Kernel.EntityFramework;

internal abstract partial class RootAdmissionStatements
{
    /// <summary>
    /// Pins the root store's namespace for the rest of the current transaction. <paramref name="writesJournal"/> also pins the
    /// sequenced journal, <paramref name="genericPlans"/> asks for generic plans, and <paramref name="prove"/> takes the
    /// catalog proof in this transaction whatever the process has proved before.
    /// </summary>
    internal abstract Task PinNamespaceAsync(KernelDb db, CancellationToken token, bool writesJournal = false, bool genericPlans = false,
        bool prove = false);

    /// <summary>Pins the root store for a commit and returns its marker, or null on a profile that pins without one.</summary>
    internal abstract Task<uint?> PinCommitNamespaceAsync(KernelDb db, bool writesJournal, CancellationToken token);

    /// <summary>Pins the qualified first-turn source of a shared inline commit: its physical identity and the issuer key.</summary>
    internal abstract Task<((uint Marker, uint Namespace, long Table) Physical, byte[] Key)> PinSharedInlineSourceAsync(KernelDb db,
        bool writesJournal, CancellationToken token);

    /// <summary>Pins the sources a playback read uses and returns the store marker.</summary>
    internal abstract Task<uint> PinPlaybackSourcesAsync(KernelDb db, CancellationToken token);

    /// <summary>Asks for generic plans for the rest of the current transaction.</summary>
    internal abstract Task UseGenericPlansAsync(KernelDb db, CancellationToken token);

    /// <summary>
    /// Pins the root source of a mark plan and reads the first-generation bindings of <paramref name="actors"/> and
    /// <paramref name="references"/> in <paramref name="partition"/>. With <paramref name="checkedFences"/> it also locks those
    /// unchanged fences and returns the database time, or null when one changed.
    /// </summary>
    internal abstract Task<(IReadOnlyList<EfStore.WorkerRoot> Roots, PostgresRootAdmission.PinnedMarkSource Source, long? FenceTime)>
        PinMarkBindingsAsync(KernelDb db, int? partition, string[] actors, string[] references,
            IReadOnlyList<PartitionFence>? checkedFences, CancellationToken token);
}
