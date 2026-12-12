namespace Kernel.EntityFramework;

internal abstract partial class RootAdmissionStatements
{
    /// <summary>
    /// The root issuer key, read from the strict admission source, or with <paramref name="readSource"/> from the read source
    /// that also serves a renamed checkpoint source. Refused as a format error when the source holds no issuer.
    /// </summary>
    internal abstract Task<byte[]> ReadIssuerKeyAsync(KernelDb db, bool readSource, CancellationToken token);

    /// <summary>The issuer's partition count when the installed virtual partitions match it exactly, or 0.</summary>
    internal abstract Task<int> ReadInstalledPartitionsAsync(KernelDb db, CancellationToken token);

    /// <summary>The actor and first creation a root reference names, or null.</summary>
    internal abstract Task<CreationAddress?> ReadFirstCreationAsync(KernelDb db, string tenant, string reference,
        CancellationToken token);

    /// <summary>Deletes the start receipts whose window has passed on the database clock; the number deleted.</summary>
    internal abstract Task<int> SweepReceiptsAsync(KernelDb db, CancellationToken token);

    /// <summary>The creator message of a root that is still pending, untracked, or null.</summary>
    internal abstract Task<MessageEntity?> ReadPendingCreatorAsync(KernelDb db, string tenant, string reference,
        CancellationToken token);
}
