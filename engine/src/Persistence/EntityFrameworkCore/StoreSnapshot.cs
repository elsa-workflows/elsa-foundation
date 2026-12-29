using System.Data.Common;
using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore;
using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities;
using Microsoft.EntityFrameworkCore;
using StoredActor = Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities.InstanceEntity;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

/// <summary>
/// The store as it is at one moment. Every query on it sees that moment, however long its queries take. It neither waits for writers nor
/// makes them wait.
/// </summary>
internal sealed class StoreSnapshot : IAsyncDisposable
{
    private readonly DbTransaction _transaction;

    private StoreSnapshot(EngineDb db, DbTransaction transaction, EngineDialect dialect, long now)
    {
        (Db, _transaction, Dialect, Now) = (db, transaction, dialect, now);
        Engine = dialect.Open(db);
    }

    internal EngineDb Db { get; }

    internal EngineDialect Dialect { get; }

    internal EngineDbContext Engine { get; }

    /// <summary>The time of the database at that moment, in Unix milliseconds.</summary>
    internal long Now { get; }

    /// <summary>Takes a snapshot, and refuses a store of another format.</summary>
    /// <param name="keepPlans">Whether the same queries run so often that planning them costs more than a better plan saves.</param>
    internal static async Task<StoreSnapshot> OpenAsync(Func<EngineDb> create, CancellationToken token, bool keepPlans = false)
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

    /// <summary>The tenant's workflow, or null when there is none or it is deleted.</summary>
    internal Task<SnapshotWorkflow?> FindWorkflowAsync(string tenant, string reference, CancellationToken token) => (
        from birth in Engine.Set<RootBirthEntity>()
        join workflow in Engine.Set<StoredActor>() on birth.Actor equals workflow.Id
        where birth.Tenant == tenant && birth.Reference == reference && !workflow.Retired
        select new SnapshotWorkflow(workflow.Id, workflow.Partition, workflow.Revision, (InstanceStatus)workflow.Status,
            workflow.TerminalRevision, workflow.TerminalAt, (History)workflow.History, workflow.ParkAt, workflow.ParkRevision)).SingleOrDefaultAsync(token);
}

/// <summary>What the readers of a workflow's messages and history need of its row.</summary>
internal sealed record SnapshotWorkflow(string Id, int Partition, long Revision, InstanceStatus Status, long? TerminalRevision,
    long? TerminalAt, History History, long? ParkAt, long? ParkRevision);
