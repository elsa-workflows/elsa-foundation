using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using static Kernel.EntityFramework.EfStore;

namespace Kernel.EntityFramework;

/// <summary>
/// The engine-specific parts of reading, erasing and expiring captured assignments (#6350 step 3): how an operation opens its
/// transaction, and how it reads and holds an assignment's disposition. The shared assignment statements stay in EfStore.
/// </summary>
internal abstract class RootAssignmentStatements
{
    internal static RootAssignmentStatements For(KernelDb db) =>
        db.Database.IsNpgsql() ? PostgresRootAssignmentStatements.Instance
        : db.Database.IsSqlite() ? SqliteRootAssignmentStatements.Instance
        : throw new NotSupportedException("Root assignment capture has no statements for this database engine.");

    /// <summary>
    /// Opens an assignment operation after the engine's store format check. Returns the transaction the operation commits, or
    /// null where a read needs none.
    /// </summary>
    internal abstract ValueTask<IDbContextTransaction?> BeginOperationAsync(KernelDb db, bool writes, CancellationToken token);

    /// <summary>
    /// The disposition of one assignment occurrence, or null when there is none, held until the transaction ends where the
    /// engine locks rows.
    /// </summary>
    internal async Task<int?> LockDispositionAsync(KernelDb db, string tenant, string reference, long revision, int ordinal,
        CancellationToken token)
    {
        FormattableString query = $"""
            SELECT "Disposition" AS "Value" FROM "FoundationAssignmentOccurrences"
            WHERE "Tenant" = {tenant} AND "Reference" = {reference} AND "Revision" = {revision} AND "Ordinal" = {ordinal}
            """;
        query = FormattableStringFactory.Create(query.Format + LockRows, query.GetArguments());
        var rows = await db.Database.SqlQuery<int>(query).ToListAsync(token);
        return rows is [var value] ? value : null;
    }

    /// <summary>The suffix that holds the read row until the transaction ends, where the engine locks rows.</summary>
    private protected abstract string LockRows { get; }
}

/// <summary>The PostgreSQL assignment statements: a pinned root operation and a row lock.</summary>
internal sealed class PostgresRootAssignmentStatements : RootAssignmentStatements
{
    internal static readonly PostgresRootAssignmentStatements Instance = new();

    private PostgresRootAssignmentStatements() { }

    internal override ValueTask<IDbContextTransaction?> BeginOperationAsync(KernelDb db, bool writes, CancellationToken token) =>
        BeginPinnedRootOperationAsync(db, token);

    private protected override string LockRows => " FOR UPDATE";
}

/// <summary>
/// The SQLite assignment statements: a write transaction after the format check, none for a read, and no row lock, since
/// SQLite has one writer.
/// </summary>
internal sealed class SqliteRootAssignmentStatements : RootAssignmentStatements
{
    internal static readonly SqliteRootAssignmentStatements Instance = new();

    private SqliteRootAssignmentStatements() { }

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

    private protected override string LockRows => "";
}
