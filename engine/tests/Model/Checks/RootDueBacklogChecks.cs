using Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Elsa.Workflows.Engine.Model.Checks;

internal static class RootDueBacklogChecks
{
    internal static async Task<int> RunAsync(bool server)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(1));
        var token = timeout.Token;
        var directory = Directory.CreateTempSubdirectory("root-due-backlog-");
        try
        {
            var builder = new DbContextOptionsBuilder<EngineDb>();
            if (server)
                builder.UseServer(ServerDatabase.Connection);
            else
            {
                builder.UseSqlite(new SqliteConnectionStringBuilder
                {
                    DataSource = Path.Combine(directory.FullName, "backlog.db"), Pooling = false
                }.ToString());
            }

            RootPublicEventHost host = new("backlog");
            EngineDb Open() => new EngineDb(builder.Options, host);
            await using var db = Open();
            var store = new ComposedStore(Open);
            if (server) Check.That(await ServerDatabase.IsEmptyAsync(db, token), "the fixture is empty");
            await ProductStore.PrepareAsync(db, token, partitions: 2);

            await DueBacklogChecks.RefusesWithoutOwnerAsync(store.WorkerStore, token);
            await store.PrepareOwnerAsync(token);
            store.BindWorkerNode();
            await DueBacklogChecks.RunAsync(db, store.WorkerStore, server, token);
            return 0;
        }
        finally { directory.Delete(recursive: true); }
    }
}
