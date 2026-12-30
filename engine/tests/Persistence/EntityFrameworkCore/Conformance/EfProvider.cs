using System.Data.Common;
using Elsa.Persistence.EntityFrameworkCore;
using Elsa.Workflows.Engine.Persistence.Conformance;
using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using MySql.Data.MySqlClient;
using Npgsql;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore.Conformance;

/// <summary>The suite's plug for <see cref="EfStore"/>: SQLite in a file; PostgreSQL, SQL Server or MySQL in a database of its own per store.</summary>
internal sealed class EfProvider(string engine, string? server, string[] flags) : IStoreProvider
{
    public string Name => $"entity framework, {engine}"
        + (flags.Contains("--m5") ? ", M5 MUTATION" : "") + (flags.Contains("--fence-ignores-count") ? ", FENCE-COUNT MUTATION" : "");

    private bool Pg => engine == "postgresql";
    internal string Engine => engine;

    public Func<EngineDb> Factory(string connection, params IInterceptor[] interceptors)
    {
        var builder = new DbContextOptionsBuilder<EngineDb>();
        _ = engine switch
        {
            "postgresql" => builder.UseNpgsql(connection),
            "sqlserver" => builder.UseSqlServer(connection),
            "mysql" => builder.UseMySQL(connection),
            _ => builder.UseSqlite(connection),
        };
        var options = builder.AddInterceptors(interceptors).Options;
        return () => new EngineDb(options, new(HostSide.Workflow) { AuthoredStandaloneTenant = HostSide.OutboxTenant });
    }

    internal IWorkerStore Store(Func<EngineDb> create, bool unfenced = false) =>
        StoreFixture.Create(create, WorkflowJournalMapping.Projection, unfenced, flags.Contains("--m5"), flags.Contains("--fence-ignores-count"));

    private string ProviderName => engine switch { "postgresql" => "PostgreSql", "sqlserver" => "SqlServer", "mysql" => "MySql", _ => "Sqlite" };

    private async Task CreateDatabaseAsync(string database)
    {
        if (engine == "sqlite") return;
        await using DbConnection connection = engine switch { "postgresql" => new NpgsqlConnection(server + ";Database=postgres"), "sqlserver" => new SqlConnection(server), _ => new MySqlConnection(server) };
        await connection.OpenAsync();
        string[] texts = [$"CREATE DATABASE {database}", .. engine == "sqlserver" ? new[] { $"ALTER DATABASE {database} SET READ_COMMITTED_SNAPSHOT ON", $"ALTER DATABASE {database} SET ALLOW_SNAPSHOT_ISOLATION ON" } : []];
        foreach (var text in texts) { await using var command = connection.CreateCommand(); command.CommandText = text; await command.ExecuteNonQueryAsync(); }
    }

    internal async Task CheckLeaseCancellationAsync()
    {
        await using var fixture = await CreateAsync(1);
        await LeaseCancellationChecks.Run(fixture.CreateContext, interceptor => Store(fixture.CreateAdmin(interceptor)), fixture.Core);
    }

    internal async Task CheckStalledTakeAsync()
    {
        await using var fixture = await CreateAsync(2);
        Console.WriteLine(Name);
        try
        {
            await StalledTakeChecks.Run(fixture.CreateContext, fixture.Core);
        }
        catch (Exception error)
        {
            // A session left open would block the fixture's DROP DATABASE: end the process instead of waiting for it.
            Console.Error.WriteLine(error);
            Environment.Exit(1);
        }
    }

    internal async Task CheckPooledSessionAsync()
    {
        await using var busy = await CreateAsync(2);
        await PooledSessionChecks.RunBusyPool(busy.Admin, (text, seen) => Store(Factory(text, seen)));
        await using var expiry = await CreateAsync(1);
        await PooledSessionChecks.RunExpiry(expiry.Admin, (text, seen) => Store(Factory(text, seen)));
    }

    internal async Task CheckFenceAsync()
    {
        await using var database = await CreateAsync(8);
        await FenceLockChecks.RunFenceAsync(database, 8);
    }

    internal async Task CheckLockOrderAsync(bool broken)
    {
        await using var database = await CreateAsync(8);
        await FenceLockChecks.RunLockOrderAsync(database, broken);
    }

    internal async Task CheckNodeLeasesAsync(string overlap, bool broken)
    {
        await using var database = await CreateAsync(8);
        await (overlap switch
        {
            "mutual-takes" => NodeLeaseDeadlockChecks.RunMutualTakesAsync(database, broken),
            "heartbeats" => NodeLeaseDeadlockChecks.RunHeartbeatsAsync(database),
            "heartbeat-and-takes" => NodeLeaseDeadlockChecks.RunHeartbeatAndTakesAsync(database),
            _ => throw new ArgumentException("node-leases mutual-takes [broken] | heartbeats | heartbeat-and-takes")
        });
    }

    internal async Task CheckLockTimeoutAsync()
    {
        await using var database = await CreateAsync(2);
        var workers = new DbConnectionStringBuilder { ConnectionString = database.Worker, [engine == "sqlserver" ? "Max Pool Size" : "maximumpoolsize"] = 1 };
        await LockTimeoutChecks.RunAsync(engine, Factory(workers.ConnectionString));
    }

    internal async Task CheckWatchdogAsync(string stage)
    {
        await using var database = await CreateAsync(1);
        await (stage switch
        {
            "blocked-commit" => WatchdogChecks.RunBlockedCommitAsync(engine, database),
            "held-fence" => WatchdogChecks.RunHeldFenceAsync(database),
            "owner-exit" => WatchdogChecks.RunOwnerExitAsync(database, noticed: true),
            "owner-exit-unnoticed" => WatchdogChecks.RunOwnerExitAsync(database, noticed: false),
            _ => throw new ArgumentException("watchdog blocked-commit | held-fence | owner-exit | owner-exit-unnoticed")
        });
    }

    internal async Task CheckNodeFormatsAsync()
    {
        await using var fixture = await CreateAsync(2);
        await NodeAdvertisementChecks.Run(fixture.CreateContext, fixture.Store);
    }

    internal async Task CheckTakeVersionsAsync()
    {
        await using var fixture = await CreateAsync(2);
        await VersionTakeChecks.Run(fixture.CreateContext, fixture.Store, fixture.NewClient(), borrowed =>
        {
            var options = new DbContextOptionsBuilder<EngineDb>().UseSqlite(borrowed).Options;
            return () => new EngineDb(options);
        });
    }

    internal async Task CheckServiceVersionsAsync()
    {
        await using var fixture = await CreateAsync(2);
        await VersionServiceChecks.Run(fixture.CreateContext, fixture.Store);
    }

    async Task<ProvidedStore> IStoreProvider.CreateAsync(int partitions, StoreSetup setup) => await CreateAsync(partitions, setup);

    internal async Task<EfDatabase> CreateAsync(int partitions, StoreSetup? setup = null)
    {
        setup ??= new();
        var counter = setup.Counting ? new Counting(Pg) : null;
        IInterceptor[] interceptors = counter is null ? [] : [counter, counter.Transactions];
        string worker, outside, admin;
        string? file = null;
        var database = "kconf_" + Guid.NewGuid().ToString("N")[..12];
        switch (engine)
        {
            case "postgresql":
                worker = $"{server};Database={database};Application Name=engine-worker;Maximum Pool Size=40";
                outside = $"{server};Database={database};Application Name=engine-outside";
                admin = $"{server};Database={database};Application Name=engine-admin";
                break;
            case "sqlserver":
                worker = $"{server};Database={database};Application Name=engine-worker;Max Pool Size=40";
                outside = $"{server};Database={database};Application Name=engine-outside";
                admin = $"{server};Database={database};Application Name=engine-admin";
                break;
            case "mysql":
                worker = $"{server};database={database};maximumpoolsize=40";
                outside = $"{server};database={database}";
                admin = $"{server};database={database};pooling=false";
                break;
            default:
                file = Path.Combine(Path.GetTempPath(), $"engine-conformance-{Guid.NewGuid():N}.db");
                worker = outside = admin = $"Data Source={file};Pooling=False";
                break;
        }
        await CreateDatabaseAsync(database);
        await EngineMigrations.ApplyAsync(ProviderName, admin, new EfMigrateOptions { Policy = EfMigratePolicy.AutoMigrate });
        await using (var db = Factory(admin)()) await EfStore.PrepareMigratedStoreAsync(db, partitions, default);
        var (open, elsewhere) = (Factory(worker, interceptors), Factory(outside));
        return new EfDatabase(this, Store(open, setup.BrokenFence), open, new ActorStore(Store(elsewhere), elsewhere), worker, admin, file, counter);
    }
}
