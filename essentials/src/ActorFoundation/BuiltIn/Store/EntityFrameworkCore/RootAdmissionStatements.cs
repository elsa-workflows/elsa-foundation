using Microsoft.EntityFrameworkCore;

namespace Kernel.EntityFramework;

/// <summary>The root issuer: the key that signs root references and the number of virtual partitions roots spread over.</summary>
internal sealed record RootIssuer(byte[] Key, int Partitions);

/// <summary>
/// The root store a transaction pinned, as its engine identifies it. Shared code reads the issuer and asks whether two pins
/// name the same physical store; only the engine's statements read the rest.
/// </summary>
internal abstract record RootSource(RootIssuer? Issuer)
{
    /// <summary>Whether <paramref name="other"/> pinned the same physical store, so a statement prepared for one fits the other.</summary>
    internal abstract bool SameStore(RootSource other);
}

/// <summary>The rows one root start writes: its receipt, its birth and its creator message.</summary>
internal sealed record RootStartRow(string Tenant, string Digest, string Reference, long WindowMs, bool ClaimFirst, Message Creator,
    string Fingerprint, bool Fits, string Header, string? Payload, string? ReplyAddress);

/// <summary>What writing a start did: whether this attempt holds the receipt, and whether its creator was enqueued with it.</summary>
internal readonly record struct RootStartWrite(bool Claimed, bool Enqueued);

/// <summary>
/// The database operations of root admission on one engine (#6350 step 3). A member owns one operation: its statements, their
/// parameters and the reading of their results. The control flow around them (placement, admission pressure, duplicate
/// replay, refusals) stays in the shared admission code. Each engine proves its physical source as that engine needs:
/// PostgreSQL checks the pinned marker and namespace in every statement, because its unqualified names follow search_path.
/// </summary>
internal abstract partial class RootAdmissionStatements
{
    internal static RootAdmissionStatements For(KernelDb db)
    {
        if (db.Database.IsNpgsql()) return PostgresRootAdmissionStatements.Instance;
        // The staged SQLite context keeps its own refusal.
        EfStore.RefuseSqliteShippedRuntime(db);
        throw new NotSupportedException("Root admission has no statements for this database engine.");
    }

    /// <summary>
    /// Pins the root store for the rest of the current transaction and reads its issuer when <paramref name="loadIssuer"/> is
    /// set. Null on a profile that pins its names without a source identity. <paramref name="prove"/> takes the catalog proof in
    /// this transaction whatever the process has proved before.
    /// </summary>
    internal abstract Task<RootSource?> PinAsync(KernelDb db, bool loadIssuer, CancellationToken token, bool prove = false);

    /// <summary>
    /// The issuer, read under the store's format lock when <paramref name="guarded"/> is set, so the read and the transaction's
    /// writes see one store format.
    /// </summary>
    internal abstract Task<RootIssuer> ReadIssuerAsync(KernelDb db, bool guarded, CancellationToken token);

    /// <summary>
    /// Locks the qualified event <paramref name="keys"/> for the rest of the current transaction, in one order for every
    /// transaction that registers or publishes on them.
    /// </summary>
    internal abstract Task LockKeysAsync(KernelDb db, string[] keys, CancellationToken token);

    /// <summary>Whether <paramref name="deadline"/>, in Unix milliseconds, is still ahead of the database clock.</summary>
    internal abstract Task<bool> IsBeforeDeadlineAsync(KernelDb db, long deadline, CancellationToken token);

    /// <summary>
    /// Claims the receipt of a start ahead of its write, when encoding the creator costs more than a lost claim should. False
    /// when a live receipt of the operation names another root.
    /// </summary>
    internal abstract Task<bool> ClaimStartReceiptAsync(KernelDb db, RootSource? source, string tenant, string digest, string reference,
        long windowMs, CancellationToken token);

    /// <summary>
    /// Writes a start in one statement: the receipt (unless claimed first), and when the receipt is this attempt's and the
    /// creator fits, the birth and the creator message.
    /// </summary>
    internal abstract Task<RootStartWrite> WriteStartAsync(KernelDb db, RootSource? source, RootStartRow row, CancellationToken token);

    /// <summary>The root the receipt of an operation names, or null; with <paramref name="liveOnly"/>, only a receipt still in its window.</summary>
    internal abstract Task<string?> ReadStartReceiptAsync(KernelDb db, RootSource? source, string tenant, string digest, bool liveOnly,
        CancellationToken token);

    /// <summary>The creation fingerprint stored with a root birth, or null when there is no birth for it.</summary>
    internal abstract Task<string?> ReadBirthFingerprintAsync(KernelDb db, RootSource? source, string tenant, string reference,
        CancellationToken token);
}
