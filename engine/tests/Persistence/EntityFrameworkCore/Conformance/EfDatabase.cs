using Elsa.Workflows.Engine.Actors;
using Elsa.Workflows.Engine.Persistence.Conformance;
using Microsoft.Data.SqlClient;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using MySql.Data.MySqlClient;
using Npgsql;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore.Conformance;

/// <summary>The database of one case, with the store in it and what the checks need to hold, watch and break its sessions.</summary>
internal sealed class EfDatabase(EfProvider provider, IWorkerStore store, Func<EngineDb> open, ActorStore outside, string worker, string admin, string? file, Counting? counter) : ProvidedStore, IWorkflowTestStore
{
    internal EngineDb CreateContext() => provider.Factory(admin)();
    internal string Admin => admin;
    internal string Worker => worker;
    internal DatabaseSessions Sessions { get; } = new(provider.Engine, provider.Factory(admin));
    /// <summary>The store itself. <see cref="Store"/> is the one that also takes the messages of the suite's actors.</summary>
    internal IWorkerStore Core => store;
    public override IWorkerStore Store { get; } = new ActorStore(store, open);
    public override Needs Lacks => Needs.Events | Needs.AnyText;
    // The column of a server takes 512 characters. SQLite has no limit.
    public override string? LargestInboxId => provider.Engine == "sqlite" ? null : "0/a!" + new string('界', 508);
    public override string MissingConsumeOutcome => "not landed";
    public override IWorkerStore NewClient() => outside;
    public override ICostCounter? Counter => counter;

    public async Task<HostSide> OpenHost()
    {
        await new RootAdmission(open, TimeSpan.Zero).VerifyOwnerAsync(HostSide.Schedule, default);
        var owner = await StoreFixture.OpenOwnerAsync(store, WorkflowContributionMappings.Mappings);
        var inbox = new Elsa.Actors.Persistence.EntityFrameworkCore.Commits.ActorInbox(open, TimeSpan.FromMinutes(5), null, null);
        return new(new DeliveryStore(open), new ReadStore(open), owner,
            (message, token) => inbox.SendAsync(message, token), (command, token) => inbox.OperateAsync(command, token),
            async (tenant, reference) => await StoreFixture.ReadAsync(open, tenant, reference) is { } row
                ? new TargetSnapshot(row.Status, row.Suspended, row.Terminal is { } end ? new(end.Revision, end.At) : null,
                    row.Park is { } park ? new(park.Revision, park.At) : null) : null,
            (tenant, reference, work) => StoreFixture.WithLockedRootAsync(open, tenant, reference, work));
    }

    internal Func<EngineDb> CreateAdmin(params IInterceptor[] interceptors) => provider.Factory(admin, interceptors);
    internal Func<EngineDb> CreateWorker(params IInterceptor[] interceptors) => provider.Factory(worker, interceptors);

    // PostgreSQL refuses a NUL in text (22021), every time. SQLite, SQL Server and MySQL store any string the
    // instance row can hold: no refused row (the case is skipped).
    public override InstanceRow? Refused(InstanceRow row) => provider.Engine == "postgresql" ? row with { State = "\u0000" + row.State } : null;

    /// <summary>A partition row whose owner has no node record, for the missing-record case.</summary>
    public override Func<string, Task>? DeleteNodeRecord => async node =>
    {
        await using var db = CreateContext();
        await db.Nodes.Where(row => row.Id == node).ExecuteDeleteAsync();
    };

    public override Task<Committed> StartPartitionContenderAsync(CommitBatch batch)
    {
        if (file is null) return base.StartPartitionContenderAsync(batch);

        // SQLite can block synchronously and has no independent lock-wait view. Bound the busy timeout
        // and keep the holder open until the contender reports the actual transient failure.
        var connection = new SqliteConnectionStringBuilder(admin) { DefaultTimeout = 1 }.ToString();
        var contender = provider.Store(provider.Factory(connection), StoreFixture.IsUnfenced(store));
        return Task.Run(async () => await contender.CommitAsync(batch));
    }

    public override async Task<bool> ObservePartitionContentionAsync(Task attempt)
    {
        if (file is null) return await Sessions.WaitAsync(1, attempt);
        await Task.WhenAny(attempt).WaitAsync(TimeSpan.FromSeconds(10));
        return false;
    }

    public override async Task<IAsyncDisposable?> HoldPartitionAsync(int partition) => await Sessions.HoldAsync(provider.Engine switch
    {
        "sqlserver" => $"""SELECT 1 FROM "elsa_engine_partition" WITH (UPDLOCK, ROWLOCK) WHERE "Id" = {partition}""",
        "sqlite" => $"""UPDATE "elsa_engine_partition" SET "Owner" = "Owner" WHERE "Id" = {partition}""",
        _ => $"""SELECT 1 FROM "elsa_engine_partition" WHERE "Id" = {partition} FOR UPDATE"""
    });

    public override Task<int> KillAsync(Random random) => file is null ? Sessions.KillWorkerAsync() : Task.FromResult(0);

    public override async ValueTask DisposeAsync()
    {
        switch (provider.Engine)
        {
            case "sqlite":
                try { File.Delete(file!); } catch (IOException) { }
                return;
            case "postgresql": NpgsqlConnection.ClearAllPools(); break;
            case "sqlserver": SqlConnection.ClearAllPools(); break;
            case "mysql": MySqlConnection.ClearAllPools(); break;
        }
        await using var db = provider.Factory(admin)();
        await db.Database.EnsureDeletedAsync();
    }
}
