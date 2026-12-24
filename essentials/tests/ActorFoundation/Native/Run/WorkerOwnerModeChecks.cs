using Kernel.Durable;
using Kernel.EntityFramework;
using Kernel.Foundation.Postgres;
using Kernel.Foundation.Sqlite;
using Kernel.Runtime.Hosting;
using Kernel.WorkflowActor;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using WorkflowActorType = Kernel.WorkflowActor.WorkflowActor;

namespace Kernel.Native.Run;

internal static class WorkerOwnerModeChecks
{
    internal static async Task<int> RunAsync(bool postgres, bool dispatcher, bool inBatch)
    {
        var folder = Directory.CreateTempSubdirectory("worker-owner-mode-");
        try { return await RunAsync(Path.Combine(folder.FullName, "mode.db"), postgres, dispatcher, inBatch); }
        finally { folder.Delete(recursive: true); }
    }

    private static async Task<int> RunAsync(string path, bool postgres, bool dispatcher, bool inBatch)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = limit.Token;
        const string tenant = "owner-a";
        var options = new DbContextOptionsBuilder<KernelDb>();
        var workflow = Wf.Workflow("ordinary-root", TestWf.WriteLine("step","done"));
        var actor = new WorkflowActorType([new NativeExecutionModel(new WorkflowRegistry().Add(workflow))]);
        var role = dispatcher ? tenant : null;
        if (postgres)
        {
            options.UseNpgsql(Environment.GetEnvironmentVariable("KERNEL_PREVIEW_POSTGRES") ?? throw new InvalidOperationException());
            await using var db = Open(null);
            Check(await PostgresFixtureDatabase.IsEmptyAsync(db, token), "fresh PostgreSQL database");
            await ProductStore.PrepareAsync(db, token, Defaults.ServerPartitions);
        }
        else
        {
            Check(!File.Exists(path),"fresh SQLite file");
            options.UseSqlite(new SqliteConnectionStringBuilder { DataSource = path, ForeignKeys = true, Pooling = false }.ToString());
            await ProductStore.InstallSqliteAsync(path, actor.Type, false, token);
        }

        await StartAndStop("first", role);
        var before = await Snapshot();
        await Refuse("wrong-role", dispatcher ? null : tenant);
        if (dispatcher) await Refuse("other-tenant", "owner-b");
        Check(await Snapshot() == before, "refusal leaves every epoch, position, owner and binding unchanged");
        await StartAndStop("next", role);
        Check(await Snapshot() != before, "matching cold successor acquired a fresh epoch");
        return 0;

        KernelDb Open(string? pickupTenant) => postgres
            ? KernelDb.ForPostgresRootShipped(options.Options,new(actor.Type,false),pickupTenant)
            : KernelDb.ForSqliteRootRuntime(options.Options,new SqliteAdmissionDefinitions(),publicEventHost:new(actor.Type,false),workerTenant:pickupTenant);

        async Task<string> Snapshot()
        {
            await using var db = Open(role);
            var row = await db.Database.SqlQueryRaw<string>("""SELECT COALESCE("WorkerTenant", 'direct') AS "Value" FROM "FoundationScheduleOwnerMode" """).SingleAsync(token);
            Check(row == (role ?? "direct"), "original binding survives");
            return row + string.Join(";", await db.Partitions.OrderBy(x => x.Id).Select(x => new { x.Epoch,x.Position,x.Owner }).ToListAsync(token));
        }

        async Task Refuse(string node, string? candidate)
        {
            try { await using var unexpected = await Start(node,candidate); }
            catch (NotSupportedException ex) when (ex.Message.Contains("same worker dispatcher and tenant"))
            {
                Check(true, node + " refused before ownership");
                return;
            }
            throw new InvalidOperationException("Unexpected startup of " + node);
        }

        async Task StartAndStop(string node, string? candidate)
        {
            await using var live = await Start(node, candidate);
            await using var db = Open(role);
            while (!await db.Partitions.AnyAsync(p => p.Owner == node, token)) await Task.Delay(20, token);
            Check(true, node + " acquired a partition");
            await live.StopAsync(token);
        }

        Task<RuntimeNode> Start(string node, string? candidate)
        {
            QualifiedWorkerPickup? pickup = candidate is null ? null : new(candidate, (_, _) => ValueTask.FromException<bool>(new Exception("no jobs expected")));
            if (!postgres) return SqliteEmbeddedHosting.StartFoundationAsync(path,node,actor,Escalate, fenceInBatch:inBatch,
                cancellationToken:token,requests:SqliteEmbeddedHosting.CreateRequests(path,node,actor.Type), workerPickup:pickup);
            Func<KernelDb> factory = () => Open(candidate);
            var requests = PostgresPreviewHosting.CreateRequests(factory,node,actor.Type);
            return PostgresPreviewHosting.StartAsync(factory,node,actor,Escalate,null,token,null,requests, fenceInBatch:inBatch,workerPickup:pickup);
        }
    }

    private static void Escalate(string error) => throw new InvalidOperationException(error);
    private static void Check(bool success, string label)
    {
        if (!success) throw new InvalidOperationException(label);
        Console.WriteLine("ok " + label);
    }
}
