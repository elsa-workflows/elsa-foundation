using System.Data.Common;
using Elsa.Actors.Persistence.Schema.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using StoredActor = Elsa.Actors.Persistence.Schema.EntityFrameworkCore.InstanceEntity;

namespace Elsa.Actors.Persistence.EntityFrameworkCore.Commits;

/// <summary>
/// The store as it is at one moment. Every query on it sees that moment, however long its queries take. It neither waits for writers nor
/// makes them wait.
/// </summary>
internal sealed class StoreSnapshot : IAsyncDisposable
{
    private readonly DbTransaction _transaction;

    private StoreSnapshot(ActorDb db, DbTransaction transaction, EngineDialect dialect, long now)
    {
        (Db, _transaction, Dialect, Now) = (db, transaction, dialect, now);
        Engine = dialect.Open(db);
    }

    internal ActorDb Db { get; }

    internal EngineDialect Dialect { get; }

    internal DbContext Engine { get; }

    /// <summary>The time of the database at that moment, in Unix milliseconds.</summary>
    internal long Now { get; }

    /// <summary>Takes a snapshot, and refuses a store of another format.</summary>
    /// <param name="keepPlans">Whether the same queries run so often that planning them costs more than a better plan saves.</param>
    internal static async Task<StoreSnapshot> OpenAsync(Func<ActorDb> create, CancellationToken token, bool keepPlans = false)
    {
        var db = create();
        DbTransaction? transaction = null;
        try
        {
            var dialect = EngineDialect.For(db);
            await db.Database.OpenConnectionAsync(token);
            transaction = await dialect.BeginSnapshotAsync(db.Database.GetDbConnection(), token);
            await db.Database.UseTransactionAsync(transaction, token);
            return new(db, transaction, dialect, await dialect.ReadSnapshotTimeAsync(db, keepPlans, token));
        }
        catch
        {
            if (transaction is not null) await EngineDialect.For(db).EndSnapshotAsync(db.Database.GetDbConnection(), transaction);
            await db.DisposeAsync();
            throw;
        }
    }

    public async ValueTask DisposeAsync()
    {
        await Engine.DisposeAsync();
        await Dialect.EndSnapshotAsync(Db.Database.GetDbConnection(), _transaction);
        await Db.DisposeAsync();
    }

    internal static async Task<ActorSnapshot> OpenActorSnapshotAsync(Func<ActorDb> create, CancellationToken token)
    {
        var snapshot = await OpenAsync(create, token);
        return new(snapshot.Engine, snapshot.Now, snapshot);
    }
}
