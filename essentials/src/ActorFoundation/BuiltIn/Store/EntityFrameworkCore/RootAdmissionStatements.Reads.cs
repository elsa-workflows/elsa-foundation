namespace Kernel.EntityFramework;

internal abstract partial class RootAdmissionStatements
{
    /// <summary>The root issuer key. Refused as a format error when the store holds no issuer.</summary>
    internal abstract Task<byte[]> ReadIssuerKeyAsync(KernelDb db, CancellationToken token);

    /// <summary>The issuer's partition count when the installed virtual partitions match it exactly, or 0.</summary>
    internal abstract Task<int> ReadInstalledPartitionsAsync(KernelDb db, CancellationToken token);

    /// <summary>The actor and first creation a root reference names, or null.</summary>
    internal abstract Task<CreationAddress?> ReadFirstCreationAsync(KernelDb db, string tenant, string reference,
        CancellationToken token);

    /// <summary>The creator message of a root that is still pending, untracked, or null.</summary>
    internal abstract Task<MessageEntity?> ReadPendingCreatorAsync(KernelDb db, string tenant, string reference,
        CancellationToken token);
}
