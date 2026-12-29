using System.Data.Common;
using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore;
using Elsa.Workflows.Engine.Actors;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

/// <summary>
/// One transaction on the store, for work that does not belong to the owner of a partition. The store's format cannot change until it
/// ends. A query sees what others committed before that query, so a query after a lock sees what the previous holder did.
/// </summary>
internal sealed class StoreTransaction : IAsyncDisposable
{
    private const int Attempts = 3;

    private readonly IDbContextTransaction _transaction;
    private readonly RootIssuer? _issuer;

    private StoreTransaction(EngineDb db, IDbContextTransaction transaction, EngineDialect dialect, StoreHead head)
    {
        (Db, _transaction, Dialect, Now, _issuer) = (db, transaction, dialect, head.Now, head.Issuer);
        Engine = dialect.Open(db);
    }

    internal EngineDb Db { get; }

    internal EngineDialect Dialect { get; }

    internal EngineDbContext Engine { get; }

    /// <summary>The time of the database when the transaction began, in Unix milliseconds.</summary>
    internal long Now { get; }

    internal RootIssuer Issuer => _issuer ?? throw StoreIssuer.Missing();

    /// <summary>The work sets this when it changed nothing after all. A commit waits for the disk, also when the work only locked rows.</summary>
    internal bool HasNoChanges { get; set; }

    /// <summary>
    /// Runs <paramref name="work"/> in one transaction and commits it. It runs the work again when another transaction got in the way, so the
    /// work keeps nothing from an earlier run.
    /// </summary>
    /// <param name="create">Opens the store.</param>
    /// <param name="work">The work, which gets <paramref name="token"/>.</param>
    /// <param name="token">Bounds the work.</param>
    /// <param name="readOnly">Whether the work writes nothing.</param>
    /// <param name="commit">Bounds the commit, when that is not up to <paramref name="token"/>.</param>
    /// <param name="committed">Runs right after the commit.</param>
    internal static async Task<T> RunAsync<T>(Func<EngineDb> create, Func<StoreTransaction, CancellationToken, Task<T>> work, CancellationToken token,
        bool readOnly = false, CancellationToken? commit = null, Action<EngineDb>? committed = null)
    {
        for (var attempt = 1; ; attempt++)
        {
            await using (var store = await OpenAsync(create, token, readOnly))
                try
                {
                    var result = await work(store, token);
                    if (store.HasNoChanges) return result;
                    token.ThrowIfCancellationRequested();
                    await store.CommitAsync(commit ?? token);
                    committed?.Invoke(store.Db);
                    return result;
                }
                catch (Exception error) when (attempt < Attempts && store.Dialect.IsConflict(error)) { }
            // The other transaction may still have to end.
            await Task.Delay(TimeSpan.FromMilliseconds(10 * attempt), token);
        }
    }

    /// <summary>Begins a transaction, and refuses a store of another format. Without <see cref="CommitAsync"/> it changes nothing.</summary>
    /// <param name="readOnly">Whether the work writes nothing. On a database with one writer at a time, it then does not wait for its turn.</param>
    internal static Task<StoreTransaction> OpenAsync(Func<EngineDb> create, CancellationToken token, bool readOnly = false) =>
        OpenAsync(create, (db, dialect) => dialect.BeginAsync(db, readOnly, token), token);

    /// <summary>Takes part in <paramref name="shared"/>. Whoever began that transaction ends it.</summary>
    internal static Task<StoreTransaction> JoinAsync(Func<EngineDb> create, DbTransaction shared, CancellationToken token) =>
        OpenAsync(create, async (db, dialect) =>
        {
            var connection = shared.Connection ?? throw new InvalidOperationException("The shared transaction has ended.");
            db.Database.SetDbConnection(connection);
            dialect.Borrow(connection);
            return (await db.Database.UseTransactionAsync(shared, token))!;
        }, token);

    private static async Task<StoreTransaction> OpenAsync(Func<EngineDb> create, Func<EngineDb, EngineDialect, Task<IDbContextTransaction>> begin,
        CancellationToken token)
    {
        var db = create();
        IDbContextTransaction? transaction = null;
        try
        {
            var dialect = EngineDialect.For(db);
            transaction = await begin(db, dialect);
            return new(db, transaction, dialect, await dialect.HoldFormatAsync(db, token));
        }
        catch
        {
            if (transaction is not null) await transaction.DisposeAsync();
            await db.DisposeAsync();
            throw;
        }
    }

    internal Task CommitAsync(CancellationToken token) => _transaction.CommitAsync(token);

    public async ValueTask DisposeAsync()
    {
        await Engine.DisposeAsync();
        await _transaction.DisposeAsync();
        await Db.DisposeAsync();
    }
}

/// <summary>What a transaction reads of the store when it begins: the time of the database in Unix milliseconds, and the issuer of its references.</summary>
internal sealed record StoreHead(long Now, RootIssuer? Issuer);
