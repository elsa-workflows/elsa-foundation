using Microsoft.EntityFrameworkCore;

namespace Kernel.EntityFramework;

/// <summary>The root issuer: the key that signs root references and the number of virtual partitions roots spread over.</summary>
internal sealed record RootIssuer(byte[] Key, int Partitions);

/// <summary>The rows one root start writes: its receipt, its birth and its creator message.</summary>
internal sealed record RootStartRow(string Tenant, string Digest, string Reference, long WindowMs, Message Creator,
    string Fingerprint, string Header, string? Payload, string? ReplyAddress);

/// <summary>What writing a start did: whether this attempt holds the receipt, and whether its creator was enqueued with it.</summary>
internal sealed record RootStartWrite(bool Claimed, bool Enqueued);

/// <summary>
/// The database operations of root admission on one engine (#6350 step 3). A member owns one operation: its statements, their
/// parameters and the reading of their results. The control flow around them (placement, admission pressure, duplicate
/// replay, refusals) stays in the shared admission code.
/// </summary>
internal abstract partial class RootAdmissionStatements
{
    internal static RootAdmissionStatements For(KernelDb db)
    {
        if (db.Database.IsNpgsql()) return PostgresRootAdmissionStatements.Instance;
        throw new NotSupportedException("Root admission has no statements for this database engine.");
    }

    /// <summary>
    /// Locks the qualified event <paramref name="keys"/> for the rest of the current transaction, in one order for every
    /// transaction that registers or publishes on them.
    /// </summary>
    internal abstract Task LockKeysAsync(KernelDb db, string[] keys, CancellationToken token);

    /// <summary>Whether <paramref name="deadline"/>, in Unix milliseconds, is still ahead of the database clock.</summary>
    internal abstract Task<bool> IsBeforeDeadlineAsync(KernelDb db, long deadline, CancellationToken token);

    /// <summary>
    /// Writes a start in one statement: the receipt, and when the receipt is this attempt's, the birth and the creator message.
    /// The receipt refers to the birth, so neither can be written ahead of the other in a statement of its own.
    /// </summary>
    internal abstract Task<RootStartWrite> WriteStartAsync(KernelDb db, RootStartRow row, CancellationToken token);

    /// <summary>The root the receipt of an operation names, or null; with <paramref name="liveOnly"/>, only a receipt still in its window.</summary>
    internal abstract Task<string?> ReadStartReceiptAsync(KernelDb db, string tenant, string digest, bool liveOnly,
        CancellationToken token);

    /// <summary>The creation fingerprint stored with a root birth, or null when there is no birth for it.</summary>
    internal abstract Task<string?> ReadBirthFingerprintAsync(KernelDb db, string tenant, string reference,
        CancellationToken token);
}
