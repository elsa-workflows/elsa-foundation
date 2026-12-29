using System.Text.RegularExpressions;
using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore;
using Elsa.Persistence.EntityFrameworkCore;
using Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;
using Elsa.Workflows.Engine.Persistence.Server;
using Elsa.Workflows.Engine.Persistence.Sqlite;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using WorkflowActorType = Elsa.Workflows.Engine.Model.WorkflowActors.WorkflowActor;

namespace Elsa.Workflows.Engine.Model.Checks;

/// <summary>A host refuses a store whose worker indexes were dropped or changed, although its migration history is current.</summary>
internal static class WorkerIndexStartupChecks
{
    private const string Tenant = "default";
    private const string Node = "worker-index-startup";
    private static readonly EfMigrateOptions Validate = new() { Policy = EfMigratePolicy.Validate };

    private static readonly (string Index, string Damage)[] Cases =
    [
        ("OriginSlot", "missing"), ("PendingResult", "missing"), ("Queued", "missing"), ("ReceiptDue", "missing"),
        ("OriginSlot", "nonunique"), ("ReceiptDue", "descending"), ("Queued", "collation"), ("PendingResult", "pattern"),
        ("OriginSlot", "prefix")
    ];

    internal static async Task<int> RunAsync(bool server)
    {
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var folder = Directory.CreateTempSubdirectory(Node);
        try
        {
            await RunAsync(Path.Combine(folder.FullName, "indexes.db"), server, budget.Token);
            return 0;
        }
        finally { folder.Delete(recursive: true); }
    }

    private static async Task RunAsync(string path, bool server, CancellationToken token)
    {
        var actor = new WorkflowActorType([]);
        var host = new RootPublicEventHost(actor.Type);
        var options = new DbContextOptionsBuilder<EngineDb>();
        if (server)
            options.UseServer(ServerDatabase.Connection);
        else
            options.UseSqlite(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());

        await using var db = Open();
        var connection = db.Database.GetConnectionString()!;
        if (server)
        {
            Check(await ServerDatabase.IsEmptyAsync(db, token), "the check uses a fresh database");
            await ServerDatabase.MigrateAsync(connection, new() { Policy = EfMigratePolicy.AutoMigrate }, token);
        }
        else await ProductStore.MigrateSqliteAsync(connection, token);

        foreach (var (index, damage) in Cases) await CheckAsync(index, damage, "a new store", PrepareAsync);
        var created = await StartingRowsAsync();
        await PrepareAsync();
        var prepared = await StartingRowsAsync();
        Check(created != prepared, "the restored indexes let the host prepare the store");
        await CheckPartitionIdentityAsync();
        foreach (var (index, damage) in Cases)
        {
            await CheckAsync(index, damage, "a prepared store", PrepareAsync);
            await CheckAsync(index, damage, "a starting worker owner", StartOwnerAsync);
            if (server) await CheckAsync(index, damage, "a host that only takes requests", () =>
                ServerHosting.OpenFoundationAsync(Open, actor.Type, ServerHosting.CreateRequests(Open, Node, actor.Type), cancellationToken: token));
        }
        if (server && ServerDatabase.IsPostgreSql)
        {
            await db.Database.ExecuteSqlRawAsync("""ALTER INDEX "IX_elsa_engine_worker_assignment_Queued" SET (fillfactor = 70)""", token);
            options.UseServer(connection + ";Options=-c quote_all_identifiers=on");
        }
        if (server && ServerDatabase.IsMySql)
            await db.Database.ExecuteSqlRawAsync("CREATE INDEX `Operator` ON `elsa_engine_worker_assignment` ((`Slot` + 1))", token);
        await PrepareAsync();
        Check(await StartingRowsAsync() == prepared, "the restored indexes, also with another fill factor, quoted definitions or an index of the operator, let the host open the store again with the same rows");

        EngineDb Open() => new(options.Options, host);

        // The host validates the migration history first, so a refusal here is about the index alone.
        async Task PrepareAsync()
        {
            if (server)
            {
                await ServerDatabase.MigrateAsync(connection, Validate, token);
                await ServerHosting.PrepareStoreAsync(options.Options, actor.Type, null, token, partitions: 1);
            }
            else
                await SqliteEmbeddedHosting.PrepareStoreAsync(path, actor.Type, publisherScope: null,
                    (file, stop) => EngineMigrations.ApplyAsync("Sqlite", file, Validate, cancellationToken: stop), token);
        }

        // A store can have the right number of partitions but the wrong addresses.
        async Task CheckPartitionIdentityAsync()
        {
            var admission = new RootAdmission(Open, TimeSpan.FromHours(1));
            var count = await admission.VerifyAsync(token);
            await db.Partitions.Where(row => row.Id == 0).ExecuteUpdateAsync(set => set.SetProperty(row => row.Id, count), token);
            try
            {
                await ExpectRefusalAsync(PrepareAsync, "the installer");
                await ExpectRefusalAsync(() => admission.VerifyAsync(token), "the request host");
            }
            finally
            {
                await db.Partitions.Where(row => row.Id == count).ExecuteUpdateAsync(set => set.SetProperty(row => row.Id, 0), token);
            }
            await PrepareAsync();
            Check(await admission.VerifyAsync(token) == count && await StartingRowsAsync() == prepared,
                "restoring the original partition addresses reopens the store with the same issuer");

            async Task ExpectRefusalAsync(Func<Task> open, string caller)
            {
                var refused = false;
                try { await open(); }
                catch (StoreFormatException error) when (error.Message.Contains("partitions", StringComparison.Ordinal)) { refused = true; }
                Check(refused && await StartingRowsAsync() == prepared && await db.Partitions.AnyAsync(row => row.Id == count, token),
                    $"{caller} refuses a shifted partition without replacing the issuer or repairing the store");
            }
        }

        async Task StartOwnerAsync()
        {
            var workers = CheckJobWorkers.For(Tenant);
            await using var owner = server
                ? await ServerHosting.StartAsync(Open, Node, actor, Escalate, null, token, null,
                    ServerHosting.CreateRequests(Open, Node, actor.Type), jobWorkers: workers)
                : await SqliteEmbeddedHosting.StartFoundationAsync(path, Node, actor, Escalate, cancellationToken: token,
                    requests: SqliteEmbeddedHosting.CreateRequests(path, Node, actor.Type), jobWorkers: workers);
        }

        async Task CheckAsync(string index, string damage, string store, Func<Task> open)
        {
            var name = "IX_elsa_engine_worker_assignment_" + index;
            await using var engine = EngineDialect.For(db).Open(db);
            var installed = engine.GetService<IDesignTimeModel>().Model.GetRelationalModel().FindTable("elsa_engine_worker_assignment", null)!
                .Indexes.Single(candidate => candidate.Name == name);
            var definition = Sql(CreateIndexOperation.CreateFrom(installed));
            var drop = Sql(new DropIndexOperation { Name = name, Table = installed.Table.Name });
            var changed = damage switch
            {
                "missing" => "",
                "nonunique" => definition.Replace("CREATE UNIQUE INDEX", "CREATE INDEX", StringComparison.Ordinal),
                "descending" => Regex.Replace(definition, @"(\WReceiptUntil\W)\)", "$1 DESC)"),
                "collation" when !server => definition.Replace("\"Actor\"", "\"Actor\" COLLATE NOCASE", StringComparison.Ordinal),
                "collation" when ServerDatabase.IsPostgreSql => definition.Replace("\"Actor\"", "\"Actor\" COLLATE \"default\"", StringComparison.Ordinal),
                "pattern" when server && ServerDatabase.IsPostgreSql => definition.Replace("\"Actor\"", "\"Actor\" text_pattern_ops", StringComparison.Ordinal),
                "prefix" when server && ServerDatabase.IsMySql => definition.Replace("`Tenant`", "`Tenant`(1)", StringComparison.Ordinal),
                "collation" or "pattern" or "prefix" => null, // Elsewhere only a column has a collation, and an index has no operator classes or prefixes.
                _ => throw new ArgumentOutOfRangeException(nameof(damage))
            };
            if (changed is null) return;
            Check(changed != definition, $"the {damage} case changes {index}");

            var before = await StartingRowsAsync();
            await db.Database.ExecuteSqlRawAsync(drop + changed, token);
            try
            {
                var refused = false;
                try { await open(); }
                catch (StoreFormatException error) when (error.Message.Contains(name, StringComparison.Ordinal)) { refused = true; }
                Check(refused, $"{store} with a {damage} {index} index is refused by name");
                Check(await StartingRowsAsync() == before && !await db.Partitions.AnyAsync(row => row.Owner != null || row.Epoch != 0, token),
                    "the refusal wrote no row and took no ownership");
            }
            finally { await db.Database.ExecuteSqlRawAsync((changed == "" ? "" : drop) + definition, token); }

            string Sql(MigrationOperation operation) => engine.GetService<IMigrationsSqlGenerator>().Generate([operation]).Single().CommandText;
        }

        async Task<string> StartingRowsAsync()
        {
            await using var engine = EngineDialect.For(db).Open(db);
            var issuer = await StoreIssuer.FindAsync(engine, token);
            return $"{await db.Partitions.CountAsync(token)}/{await db.Nodes.CountAsync(token)}/{(issuer is null ? "none" : Convert.ToHexString(issuer.Key))}";
        }
    }

    private static void Escalate(string error) => throw new InvalidOperationException(error);

    private static void Check(bool success, string message)
    {
        if (!success) throw new InvalidOperationException(message);
        Console.WriteLine("ok " + message);
    }
}
