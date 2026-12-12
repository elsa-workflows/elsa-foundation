using System.Data;
using System.Data.Common;
using Elsa.Persistence.EntityFramework;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Storage;

namespace Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Stores;

/// <summary>
/// How an admission transaction holds the Runtime rows that authorise a start until it commits, per engine (#6350), and
/// how it lends that transaction to the kernel's write. Engines with row locks read the slot, source, protection row and
/// material coordination row under READ COMMITTED with a lock clause. The others run SERIALIZABLE: the slot and source
/// are fenced with an update that leaves them unchanged, and the protection row is read under that isolation.
/// </summary>
internal sealed class AdmissionRowLock
{
    private static readonly AdmissionRowLock Postgres = new(IsolationLevel.ReadCommitted, " FOR SHARE", " FOR UPDATE",
        sharesKernelTransaction: true, restoresSearchPath: true);
    private static readonly AdmissionRowLock Serializable = new(IsolationLevel.Serializable, null, null,
        sharesKernelTransaction: false, restoresSearchPath: false);

    private readonly string? _share, _update;
    private readonly bool _restoresSearchPath;

    private AdmissionRowLock(IsolationLevel isolation, string? share, string? update, bool sharesKernelTransaction, bool restoresSearchPath)
    {
        Isolation = isolation;
        _share = share;
        _update = update;
        SharesKernelTransaction = sharesKernelTransaction;
        _restoresSearchPath = restoresSearchPath;
    }

    internal static AdmissionRowLock For(DbContext context) =>
        context.Database.ProviderName == EfProviderNames.PostgreSql ? Postgres : Serializable;

    /// <summary>The isolation level of an admission transaction on this engine.</summary>
    internal IsolationLevel Isolation { get; }

    /// <summary>Whether the kernel store on this engine can write a start on the admission transaction (#6350): PostgreSQL today.</summary>
    internal bool SharesKernelTransaction { get; }

    /// <summary>Whether the engine locks the rows it reads; false means SERIALIZABLE with fence updates.</summary>
    internal bool LocksRows => _share is not null;

    internal static Task<TEntity?> ReadAsync<TEntity>(RuntimeDbContext context, string id, CancellationToken token,
        string keyProperty = "Id", bool forUpdate = false) where TEntity : class =>
        Query<TEntity>(context, id, keyProperty, forUpdate).SingleOrDefaultAsync(token);

    /// <summary>The row with this key, locked until the admission transaction ends.</summary>
    internal static IQueryable<TEntity> Query<TEntity>(RuntimeDbContext context, string id,
        string keyProperty = "Id", bool forUpdate = false) where TEntity : class
    {
        var engine = For(context);
        if (!engine.LocksRows || context.Database.CurrentTransaction?.GetDbTransaction().IsolationLevel is not
            (IsolationLevel.ReadCommitted or IsolationLevel.Serializable))
            throw new InvalidOperationException("Admission row locks require an owned transaction on an engine with row locks.");

        var entity = context.Model.FindEntityType(typeof(TEntity)) ?? throw new InvalidOperationException("Missing admission entity mapping.");
        var table = entity.GetTableName() ?? throw new InvalidOperationException("Missing admission table mapping.");
        var schema = entity.GetSchema();
        var store = StoreObjectIdentifier.Table(table, schema);
        var idColumn = entity.FindProperty(keyProperty)?.GetColumnName(store) ?? throw new InvalidOperationException("Missing admission ID mapping.");
        var quote = context.GetService<ISqlGenerationHelper>();
        var sql = engine.SelectLocked(quote.DelimitIdentifier(table, schema), quote.DelimitIdentifier(idColumn) + " = {0}", forUpdate);
        var rows = context.Set<TEntity>().FromSqlRaw(sql, id);
        return forUpdate ? rows : rows.AsNoTracking();
    }

    /// <summary>
    /// A select of every column of <paramref name="table"/> that locks the rows it reads until the transaction ends, shared or
    /// for update. The engine owns the whole statement because engines place the lock differently: PostgreSQL and MySQL
    /// after the filter, SQL Server as a hint on the table.
    /// </summary>
    internal string SelectLocked(string table, string filter, bool forUpdate) =>
        "SELECT * FROM " + table + " WHERE " + filter +
        ((forUpdate ? _update : _share) ?? throw new NotSupportedException("This engine fences admission rows with updates."));

    /// <summary>
    /// Calls the Actor Foundation write on the admission transaction. On PostgreSQL the borrowed Actor DbContext pins its
    /// own namespace with SET LOCAL, so the Runtime path is restored before any Runtime row is resolved again, also when the
    /// modules use different schemas.
    /// </summary>
    internal async ValueTask<bool> WriteSharedAdmissionAsync(DbContext context, IDbContextTransaction transaction,
        Func<DbTransaction, CancellationToken, ValueTask<bool>> admit, CancellationToken token)
    {
        if (!_restoresSearchPath) return await admit(transaction.GetDbTransaction(), token);
        var path = await context.Database.SqlQueryRaw<string>("""SELECT pg_catalog.current_setting('search_path') AS "Value" """)
            .SingleAsync(token);
        if (!await admit(transaction.GetDbTransaction(), token)) return false;
        await context.Database.ExecuteSqlInterpolatedAsync($"""SELECT pg_catalog.set_config('search_path', {path}, true)""", token);
        return true;
    }
}
