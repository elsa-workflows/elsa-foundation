using Kernel.Durable;
using Microsoft.EntityFrameworkCore;

namespace Kernel.EntityFramework;

/// <summary>
/// The database operations of a root's no-turn refusal for one engine (#6350 step 3): reading the one witnessed envelope and
/// settling it. A member owns one operation's statements, parameters and result reading.
/// </summary>
internal abstract class RootRefusalStatements
{
    internal static RootRefusalStatements For(KernelDb db) =>
        db.Database.IsNpgsql() ? PostgresRootRefusalStatements.Instance
        : db.Database.IsSqlite() ? SqliteRootRefusalStatements.Instance
        : throw new NotSupportedException("Root refusal has no statements for this database engine.");

    /// <summary>Whether the statements bind the refused envelope to the checkpoint's source marker.</summary>
    internal abstract bool BindsMarker { get; }

    /// <summary>
    /// The root's due, pending envelope <paramref name="key"/> from its first birth, and for a creator before its first checkpoint.
    /// The row is held until the transaction ends.
    /// </summary>
    internal abstract Task<MessageEntity?> ReadRefusedAsync(KernelDb db, EfStore.WorkerRoot root, InboxKey key, uint? marker,
        CancellationToken token);

    /// <summary>Decodes a creator row this engine stored.</summary>
    internal abstract Message DecodeCreator(MessageEntity row, bool children);

    /// <summary>
    /// Settles the refused envelope <paramref name="key"/> under the same checks as the read: deletes it, or with
    /// <paramref name="keep"/> marks it done and clears its body. Returns how many rows it settled.
    /// </summary>
    internal abstract Task<int> SettleAsync(KernelDb db, EfStore.WorkerRoot root, InboxKey key, uint? marker, bool keep,
        CancellationToken token);
}
