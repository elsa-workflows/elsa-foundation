using Microsoft.EntityFrameworkCore;

namespace Kernel.EntityFramework;

/// <summary>
/// The database operations of caller-key admission for one engine (#6350 step 3). A member owns one operation's statements,
/// parameters and result reading. <c>fence</c> is the caller's engine-specific source check, applied to the member's statement
/// text; members that write return the number of rows they wrote.
/// </summary>
internal abstract class RootKeyedStatements
{
    internal sealed record StoredBinding(bool SourceReady, byte[]? KeyBytes, string? Actor, int? Partition,
        long? Generation, string? Reference, long? ReuseAfter);
    internal sealed record Receipt(bool SourceReady, string? Fingerprint, long? Generation, string? Reference);
    internal sealed record Predecessor(bool SourceReady, bool Retired, bool HasCascadeObligation);

    internal static RootKeyedStatements For(KernelDb db) =>
        db.Database.IsNpgsql() ? PostgresRootKeyedStatements.Instance
        : db.Database.IsSqlite() ? SqliteRootKeyedStatements.Instance
        : throw new NotSupportedException("Caller-key admission has no statements for this database engine.");

    /// <summary>The tenant's binding of the key digest, if any, with whether the admission source is ready.</summary>
    internal abstract Task<StoredBinding> ReadBindingAsync(KernelDb db, string tenant, string keyDigest,
        Func<FormattableString, FormattableString> fence, CancellationToken token);

    /// <summary>The logical actor's receipt of the operation, if any, with whether the admission source is ready.</summary>
    internal abstract Task<Receipt> ReadReceiptAsync(KernelDb db, string actor, string operation,
        Func<FormattableString, FormattableString> fence, CancellationToken token);

    /// <summary>
    /// Whether the prior life's checkpoint is retired and whether a child cascade still holds it, with whether the admission
    /// source is ready.
    /// </summary>
    internal abstract Task<Predecessor> ReadPredecessorAsync(KernelDb db, string tenant, RootKeyedAdmission.Life prior, int partition,
        Func<FormattableString, FormattableString> fence, CancellationToken token);

    /// <summary>The database clock in Unix milliseconds.</summary>
    internal abstract Task<long> ReadClockAsync(KernelDb db, CancellationToken token);

    /// <summary>Inserts the birth of the life's root.</summary>
    internal abstract Task<int> InsertBirthAsync(KernelDb db, string tenant, RootKeyedAdmission.Life life, int partition,
        string creator, string? birth, string? executable, Func<FormattableString, FormattableString> fence, CancellationToken token);

    /// <summary>Binds the key to its first life.</summary>
    internal abstract Task<int> InsertBindingAsync(KernelDb db, string tenant, string keyDigest, byte[] keyBytes, string logicalActor,
        int partition, RootKeyedAdmission.Life life, long reuseAfter, Func<FormattableString, FormattableString> fence,
        CancellationToken token);

    /// <summary>Moves the key's binding from the current life to the next one.</summary>
    internal abstract Task<int> AdvanceBindingAsync(KernelDb db, string tenant, string keyDigest, string logicalActor,
        RootKeyedAdmission.Life current, RootKeyedAdmission.Life life, long reuseAfter, Func<FormattableString, FormattableString> fence,
        CancellationToken token);

    /// <summary>Enqueues one message for the life's root, and fails unless exactly one row was written.</summary>
    internal abstract Task EnqueueAsync(KernelDb db, string actor, int partition, string id, long scope, string kind, string header,
        string? payload, long? due, long? keepUntil, string? replyTo, Func<FormattableString, FormattableString> fence,
        CancellationToken token);

    /// <summary>Records the operation's receipt against the life it was admitted to.</summary>
    internal abstract Task<int> InsertReceiptAsync(KernelDb db, string actor, string operation, string fingerprint,
        RootKeyedAdmission.Life life, Func<FormattableString, FormattableString> fence, CancellationToken token);
}
