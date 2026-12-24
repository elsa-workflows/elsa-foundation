using Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore;
using Elsa.Persistence.EntityFramework;
using Kernel.EntityFramework;
using Kernel.Foundation.Postgres;
using Kernel.Foundation.Sqlite;
using Kernel.Runtime.Hosting;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using WorkflowActorType = Kernel.WorkflowActor.WorkflowActor;

namespace Kernel.Native.Run;

/// <summary>A host refuses a store whose worker indexes were dropped or changed, although its migration history is current.</summary>
internal static class WorkerIndexStartupChecks
{
    private const string Tenant = "default";
    private const string Node = "worker-index-startup";
    private static readonly EfMigrateOptions Validate = new() { Policy = EfMigratePolicy.Validate };

    private static readonly (string Index, string Damage)[] Cases =
    [
        ("OriginSlot", "missing"), ("PendingResult", "missing"), ("Queued", "missing"), ("ReceiptDue", "missing"),
        ("OriginSlot", "nonunique"), ("ReceiptDue", "descending"), ("Queued", "collation"), ("PendingResult", "pattern")
    ];

    internal static async Task<int> RunAsync(bool postgres)
    {
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var folder = Directory.CreateTempSubdirectory(Node);
        try
        {
            await RunAsync(Path.Combine(folder.FullName, "indexes.db"), postgres, budget.Token);
            return 0;
        }
        finally { folder.Delete(recursive: true); }
    }

    private static async Task RunAsync(string path, bool postgres, CancellationToken token)
    {
        var actor = new WorkflowActorType([]);
        var host = new RootPublicEventHost(actor.Type, false);
        var options = new DbContextOptionsBuilder<KernelDb>();
        if (postgres)
            options.UseNpgsql(Environment.GetEnvironmentVariable("KERNEL_PREVIEW_POSTGRES") ??
                throw new InvalidOperationException("Set KERNEL_PREVIEW_POSTGRES to a fresh database."));
        else
            options.UseSqlite(new SqliteConnectionStringBuilder { DataSource = path, ForeignKeys = true, Pooling = false }.ToString());

        await using var db = Open();
        var connection = db.Database.GetConnectionString()!;
        if (postgres)
        {
            Check(await PostgresFixtureDatabase.IsEmptyAsync(db, token), "the check uses a fresh PostgreSQL database");
            await ActorFoundationMigrations.ApplyPostgreSqlAsync(connection, new() { Policy = EfMigratePolicy.AutoMigrate }, cancellationToken: token);
        }
        else await ProductStore.MigrateSqliteAsync(connection, token);

        foreach (var (index, damage) in Cases) await CheckAsync(index, damage, "a new store", PrepareAsync);
        var created = await StartingRowsAsync();
        await PrepareAsync();
        var prepared = await StartingRowsAsync();
        Check(created != prepared, "the restored indexes let the host prepare the store");
        foreach (var (index, damage) in Cases)
        {
            await CheckAsync(index, damage, "a prepared store", PrepareAsync);
            await CheckAsync(index, damage, "a starting worker owner", StartOwnerAsync);
        }
        if (postgres)
        {
            await db.Database.ExecuteSqlRawAsync("""ALTER INDEX "IX_FoundationWorkerAssignments_Queued" SET (fillfactor = 70)""", token);
            options.UseNpgsql(connection + ";Options=-c quote_all_identifiers=on");
        }
        await PrepareAsync();
        Check(await StartingRowsAsync() == prepared, "the restored indexes, also with another fill factor or quoted definitions, let the host open the store again with the same rows");

        KernelDb Open() => postgres
            ? KernelDb.ForPostgresRootShipped(options.Options, host, Tenant)
            : KernelDb.ForSqliteRootRuntime(options.Options, new SqliteAdmissionDefinitions(), publicEventHost: host, workerTenant: Tenant);

        // The host validates the migration history first, so a refusal here is about the index alone.
        async Task PrepareAsync()
        {
            if (postgres)
            {
                await ActorFoundationMigrations.ApplyPostgreSqlAsync(connection, Validate, cancellationToken: token);
                await PostgresPreviewHosting.PrepareStoreAsync(options.Options, actor.Type, false, null, token, partitions: 1);
            }
            else
                await SqliteEmbeddedHosting.PrepareStoreAsync(path, actor.Type, protectsStarts: false, publisherScope: null,
                    (file, stop) => ActorFoundationMigrations.ApplySqliteAsync(file, Validate, stop), token);
        }

        async Task StartOwnerAsync()
        {
            var pickup = new QualifiedWorkerPickup(Tenant, (_, _) => ValueTask.FromResult(false));
            await using var owner = postgres
                ? await PostgresPreviewHosting.StartAsync(Open, Node, actor, Escalate, null, token, null,
                    PostgresPreviewHosting.CreateRequests(Open, Node, actor.Type), workerPickup: pickup)
                : await SqliteEmbeddedHosting.StartFoundationAsync(path, Node, actor, Escalate, cancellationToken: token,
                    requests: SqliteEmbeddedHosting.CreateRequests(path, Node, actor.Type), workerPickup: pickup);
        }

        async Task CheckAsync(string index, string damage, string store, Func<Task> open)
        {
            var name = "IX_FoundationWorkerAssignments_" + index;
            var definition = await (postgres
                ? db.Database.SqlQuery<string>($"""SELECT indexdef AS "Value" FROM pg_catalog.pg_indexes WHERE indexname = {name}""")
                : db.Database.SqlQuery<string>($"""SELECT sql AS "Value" FROM sqlite_schema WHERE name = {name}""")).SingleAsync(token);
            var changed = damage switch
            {
                "missing" => "",
                "nonunique" => definition.Replace("CREATE UNIQUE INDEX", "CREATE INDEX", StringComparison.Ordinal),
                "descending" => definition.Replace("\"ReceiptUntil\")", "\"ReceiptUntil\" DESC)", StringComparison.Ordinal),
                "collation" => definition.Replace("\"Actor\"", $"\"Actor\" COLLATE {(postgres ? "\"default\"" : "NOCASE")}", StringComparison.Ordinal),
                "pattern" when postgres => definition.Replace("\"Actor\"", "\"Actor\" text_pattern_ops", StringComparison.Ordinal),
                "pattern" => null, // SQLite has no operator classes.
                _ => throw new ArgumentOutOfRangeException(nameof(damage))
            };
            if (changed is null) return;
            Check(changed != definition, $"the {damage} case changes {index}");

            var before = await StartingRowsAsync();
            await db.Database.ExecuteSqlRawAsync($"""DROP INDEX "{name}"; {changed}""", token);
            try
            {
                var refused = false;
                try { await open(); }
                catch (StoreFormatException error) when (error.Message.Contains(name, StringComparison.Ordinal)) { refused = true; }
                Check(refused, $"{store} with a {damage} {index} index is refused by name");
                Check(await StartingRowsAsync() == before && !await db.Partitions.AnyAsync(row => row.Owner != null || row.Epoch != 0, token),
                    "the refusal wrote no row and took no ownership");
            }
            finally { await db.Database.ExecuteSqlRawAsync($"""DROP INDEX IF EXISTS "{name}"; {definition}""", token); }
        }

        Task<string> StartingRowsAsync() => db.Database.SqlQueryRaw<string>($"""
            SELECT (SELECT count(*) FROM "Partitions") || '/' || (SELECT count(*) FROM "Projections") || '/' ||
                coalesce((SELECT {(postgres ? """encode("Key", 'hex')""" : """hex("Key")""")} FROM "FoundationRootIssuer"), 'none') AS "Value"
            """).SingleAsync(token);
    }

    private static void Escalate(string error) => throw new InvalidOperationException(error);

    private static void Check(bool success, string message)
    {
        if (!success) throw new InvalidOperationException(message);
        Console.WriteLine("ok " + message);
    }
}
