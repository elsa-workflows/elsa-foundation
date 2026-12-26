using System.Data.Common;
using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore;
using Elsa.Workflows.Engine.Actors;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

/// <summary>
/// One transaction on the store, for work that does not belong to the owner of a partition. The store's format cannot change until it
/// ends. A query sees what others committed before that query, so a query after a lock sees what the previous holder did. Without
/// <see cref="CommitAsync"/> it changes nothing.
/// </summary>
internal sealed class StoreTransaction : IAsyncDisposable
{
    private readonly IDbContextTransaction _transaction;
    private readonly RootIssuer? _issuer;

    private StoreTransaction(KernelDb db, IDbContextTransaction transaction, EngineDialect dialect, StoreHead head)
    {
        (Db, _transaction, Dialect, Now, _issuer) = (db, transaction, dialect, head.Now, head.Issuer);
        Engine = dialect.Open(db);
    }

    internal KernelDb Db { get; }

    internal EngineDialect Dialect { get; }

    internal ActorFoundationDbContext Engine { get; }

    /// <summary>The time of the database when the transaction began, in Unix milliseconds.</summary>
    internal long Now { get; }

    internal RootIssuer Issuer => _issuer ?? throw StoreIssuer.Missing();

    /// <summary>Begins a transaction, and refuses a store of another format.</summary>
    /// <param name="readOnly">Whether the work writes nothing. On a database with one writer at a time, it then does not wait for its turn.</param>
    internal static Task<StoreTransaction> OpenAsync(Func<KernelDb> create, CancellationToken token, bool readOnly = false) =>
        OpenAsync(create, (db, dialect) => dialect.BeginAsync(db, readOnly, token), token);

    /// <summary>Takes part in <paramref name="shared"/>. Whoever began that transaction ends it.</summary>
    internal static Task<StoreTransaction> JoinAsync(Func<KernelDb> create, DbTransaction shared, CancellationToken token) =>
        OpenAsync(create, async (db, _) =>
        {
            db.Database.SetDbConnection(shared.Connection ?? throw new InvalidOperationException("The shared transaction has ended."));
            return (await db.Database.UseTransactionAsync(shared, token))!;
        }, token);

    private static async Task<StoreTransaction> OpenAsync(Func<KernelDb> create, Func<KernelDb, EngineDialect, Task<IDbContextTransaction>> begin,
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
