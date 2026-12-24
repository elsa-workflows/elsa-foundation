using System.Reflection;
using Kernel.Durable;
using Kernel.EntityFramework;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Contract = Kernel.Foundation.Contracts;

namespace Kernel.Native.Run;

/// <summary>
/// The store holds these rules without database triggers (#7095): only the checkpoint writer changes a tenant's run, a journal
/// entry comes with the row write that proves its revision, and an operator outcome entry comes with its command.
/// </summary>
internal static class TenantRunRuleChecks
{
    private const string Tenant = "tenant-run-rules";
    private const string Outcome = """{"Outcome":"refused","Operation":"operator/none","Reason":"selection"}""";
    private static readonly TimeSpan LeaseTime = TimeSpan.FromMinutes(1);

    internal static async Task<int> RunAsync(bool postgres, bool fenceInBatch)
    {
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = budget.Token;
        var directory = postgres ? null : Directory.CreateTempSubdirectory("tenant-run-rules-");
        try
        {
            var options = new DbContextOptionsBuilder<KernelDb>();
            if (postgres)
                options.UseNpgsql(Environment.GetEnvironmentVariable("KERNEL_PREVIEW_POSTGRES")
                    ?? throw new InvalidOperationException("Use an empty PostgreSQL qualification database."));
            else
                options.UseSqlite(new SqliteConnectionStringBuilder
                {
                    DataSource = Path.Combine(directory!.FullName, "rules.db"), ForeignKeys = true
                }.ConnectionString);
            var definitions = new SqliteAdmissionDefinitions();
            KernelDb Open() => postgres ? KernelDb.ForPostgresRootMultiTimedJobQualification(options.Options)
                : KernelDb.ForSqliteRootMultiTimedJobQualification(options.Options, definitions);
            EfStore NewStore(CommitSql writer = CommitSql.Owned) => new(Open, postgres, fenceInBatch) { CommitSql = writer };

            var store = NewStore();
            string reference;
            if (postgres)
            {
                await store.CreateAsync(1);
                var admission = new PostgresRootAdmission(Open, TimeSpan.Zero);
                await admission.InstallAsync(token);
                reference = (await admission.AdmitAsync(Tenant, "root", new(Waiting.ActorType, "root"), cancellationToken: token)).Reference;
            }
            else
            {
                await using var db = Open();
                await EfStore.InstallSqliteShippedAsync(db, 1, token);
                reference = (await new SqliteRootAdmission(Open, TimeSpan.Zero, definitions)
                    .StartAsync(Tenant, "root", new(Waiting.ActorType, "root"), null, null, token)).Actor!.Value.Id;
            }

            // The checkpoint writer itself refuses an outcome entry on a turn that carries no operator command.
            var refused = 0;
            var transport = DispatchProxy.Create<IKernelStore, PostgresRootParkOpeningChecks.ObservedCommit>();
            var observed = (PostgresRootParkOpeningChecks.ObservedCommit)(object)transport;
            observed.Store = store;
            observed.Write = async (batch, ct) =>
            {
                if (batch.Turns is [{ Row: not null } turn] && refused == 0)
                {
                    try { await store.CommitAsync(batch with { Turns = [turn with { Journal = Outcome }] }, ct); }
                    catch (NotSupportedException error) when (error.Message == "The PostgreSQL root owner cannot persist this batch without dropping effects.")
                    { refused++; }
                }
                return await store.CommitAsync(batch, ct);
            };
            var actor = new Waiting();
            await store.EnableRootSelfSendsAsync(token);
            await store.EnableRootJobsAsync(token);
            var scope = postgres ? store.BindWorkerNode(actor.Withholds) : store.BindSqliteWorkerNode(actor.Withholds);
            var adapter = new ActorAdapter(new EfStore.RootHeaders(scope), actor, store.RootSelfIssuer,
                rootJobHandle: store.RootJobHandle, rootTimedJobClock: store.ReadRootTimedJobPublicationTimeAsync);
            await using (var worker = new Worker("owner", 0, transport, adapter, new WorkerOptions { Lease = LeaseTime }))
            {
                Check(await new DurableHost([worker]).ActivateAsync(0, token) == worker, "the owner takes the partition");
                while (await store.ReadFirstRootAsync(Tenant, reference, token) is null)
                {
                    await worker.WokenAsync(null, token);
                    await worker.RunAsync(token);
                }
            }
            Check(refused == 1, "the checkpoint writer refuses an operator outcome entry that comes without its command");

            var run = (await store.ReadFirstRootAsync(Tenant, reference, token))!;
            var before = await SnapshotAsync();
            foreach (var writer in new[] { CommitSql.Owned, CommitSql.EntityFramework })
            {
                var plain = NewStore(writer);
                var lease = await plain.TakeAsync(0, "plain-" + writer, LeaseTime, token) ?? throw new InvalidOperationException("The plain owner needs the partition.");
                var row = new InstanceRow(run.Actor.Id, Waiting.ActorType, "", InstanceStatus.Running, "\"changed\"", run.Revision, null) { NextJobGeneration = run.NextJobGeneration };
                var next = row with { Revision = row.Revision + 1 };
                Check(!await LandsAsync(plain, lease, new(row.Id, next, row.Revision, [], [], [], [], [], "[]")),
                    $"{writer}: an ordinary turn does not update a tenant's run at its exact revision");
                Check(!await LandsAsync(plain, lease, new(row.Id, null, row.Revision, [], [], [], [], [], null, Unsubscribe: true, Delete: true)),
                    $"{writer}: an ordinary turn does not delete a tenant's run at its exact revision");
                foreach (var journal in new[] { "[]", Outcome })
                    try
                    {
                        await LandsAsync(plain, lease, new(row.Id, null, null, [], [], [], [], [], journal));
                        throw new InvalidOperationException($"{writer}: a lone journal entry committed.");
                    }
                    catch (StoreException error) when (error.Failure == Failure.Definite) { }
                Check(await SnapshotAsync() == before, $"{writer}: the refused turns leave the run, its journal and the fence position unchanged");

                // The same shapes on a run without a tenant still commit.
                var own = new InstanceRow("0/plain-" + writer, "model", "definition", InstanceStatus.Running, "{}", 1, null);
                Check(await LandsAsync(plain, lease, new(own.Id, own, null, [], [], [], [], [], "[]")), $"{writer}: a run without a tenant starts");
                Check(await LandsAsync(plain, lease with { Position = lease.Position + 1 },
                        new(own.Id, own with { Revision = 2, Status = InstanceStatus.Finished }, 1, [], [], [], [], [], "[]")) &&
                    await LandsAsync(plain, lease with { Position = lease.Position + 2 },
                        new(own.Id, null, 2, [], [], [], [], [], null, Unsubscribe: true, Delete: true)),
                    $"{writer}: a run without a tenant is updated and deleted by ordinary turns");
                await plain.ReleaseAsync(0, lease.Epoch, token);
                before = await SnapshotAsync();
            }
            return 0;

            static async Task<bool> LandsAsync(EfStore plain, Lease lease, TurnCommit turn) =>
                (await plain.CommitAsync(new(0, lease.Epoch, lease.Position, LeaseTime, false, [turn], [], []))).Landed;

            async Task<string> SnapshotAsync()
            {
                await using var db = Open();
                var saved = await store.ReadFirstRootAsync(Tenant, reference, token);
                return Json.Write(new
                {
                    saved!.Revision, saved.State, saved.Status,
                    Journal = await db.Journal.Where(entry => entry.Instance == run.Actor.Id).OrderBy(entry => entry.Position).Select(entry => entry.Entries).ToListAsync(token),
                    Position = await db.Partitions.Select(partition => partition.Position).SingleAsync(token)
                });
            }
        }
        finally { directory?.Delete(recursive: true); }
    }

    private sealed class Waiting : Contract.IActorType
    {
        internal const string ActorType = "tenant-run-rules";
        public string Type => ActorType;
        public bool Withholds(Contract.ActorHeader header) => false;
        public Contract.RestorePlan RestoreWaits(Contract.ActorHeader header, string state) => new([], [], []);
        public long TerminalGrowth(Contract.ActorHeader header, string state) => 0;
        public bool ProtectsDeletion(Contract.ActorHeader header, string state, long now) => false;
        public ValueTask<object?> ExecuteJobAsync(Contract.IJob job, CancellationToken cancellationToken) => throw new NotSupportedException();
        public ValueTask TurnAsync(Contract.IActorTurn turn, CancellationToken cancellationToken)
        {
            turn.State = "\"waiting\"";
            return ValueTask.CompletedTask;
        }
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
        Console.WriteLine("ok " + message);
    }
}
