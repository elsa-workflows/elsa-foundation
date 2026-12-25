using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using static Kernel.EntityFramework.EfStore;

namespace Kernel.EntityFramework;

/// <summary>
/// What differs per engine when recorded values are read, erased or expired: how the operation opens its transaction and
/// store check, and how it holds the rows it selects.
/// </summary>
internal abstract class RecordedValueStatements
{
    internal static RecordedValueStatements For(KernelDb db) =>
        db.Database.IsNpgsql() ? PostgresRecordedValueStatements.Instance
        : db.Database.IsSqlite() ? SqliteRecordedValueStatements.Instance
        : throw new NotSupportedException("Recorded values have no statements for this database engine.");

    /// <summary>Opens the operation. A SQLite read opens no transaction and returns null.</summary>
    internal abstract ValueTask<IDbContextTransaction?> BeginOperationAsync(KernelDb db, bool writes, CancellationToken token);

    /// <summary>The suffix of a SELECT that holds the rows it returns until the transaction ends.</summary>
    internal abstract string HoldRows { get; }

    /// <summary>The suffix of a SELECT that holds the rows it returns and passes over rows another host holds.</summary>
    internal abstract string ClaimRows { get; }
}

internal sealed class PostgresRecordedValueStatements : RecordedValueStatements
{
    internal static readonly PostgresRecordedValueStatements Instance = new();

    private PostgresRecordedValueStatements() { }

    internal override ValueTask<IDbContextTransaction?> BeginOperationAsync(KernelDb db, bool writes, CancellationToken token) =>
        BeginPinnedRootOperationAsync(db, token);

    internal override string HoldRows => " FOR UPDATE";
    internal override string ClaimRows => " FOR UPDATE SKIP LOCKED";
}

/// <summary>SQLite has one writer, so it needs no row locks.</summary>
internal sealed class SqliteRecordedValueStatements : RecordedValueStatements
{
    internal static readonly SqliteRecordedValueStatements Instance = new();

    private SqliteRecordedValueStatements() { }

    internal override async ValueTask<IDbContextTransaction?> BeginOperationAsync(KernelDb db, bool writes, CancellationToken token)
    {
        if (!writes)
        {
            await RequireSqliteOperationalFormatAsync(db, token);
            return null;
        }

        var transaction = await db.Database.BeginTransactionAsync(token);
        try
        {
            await RequireSqliteOperationalFormatAsync(db, token);
            return transaction;
        }
        catch
        {
            await transaction.DisposeAsync();
            throw;
        }
    }

    internal override string HoldRows => "";
    internal override string ClaimRows => "";
}
