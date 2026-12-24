using System.Data.Common;
using System.Reflection;
using System.Text.Json;
using Elsa.ActorFoundation.Hosting;
using Kernel.Durable;
using Kernel.EntityFramework;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Contract = Kernel.Foundation.Contracts;

namespace Kernel.Native.Run;

internal static partial class StockParkWorkerChecks
{
    internal static async Task<int> RunProviderGuardsAsync(bool postgres, bool fenceInBatch)
    {
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(55));
        var token = budget.Token;
        const string rollback = "Forced rollback after the parked timed job exchange";
        var lease = TimeSpan.FromSeconds(35);
        var directory = postgres ? null : Directory.CreateTempSubdirectory("parked-timed-guards-");
        try
        {
            var connection = postgres
                ? Environment.GetEnvironmentVariable("QA_STOCK_PARK_POSTGRES")
                    ?? throw new InvalidOperationException("Set an empty private PostgreSQL fixture database.")
                : new SqliteConnectionStringBuilder { DataSource = Path.Combine(directory!.FullName, "park.db"), ForeignKeys = true }.ToString();
            var options = new DbContextOptionsBuilder<KernelDb>();
            if (postgres) options.UseNpgsql(connection);
            else options.UseSqlite(connection);
            var injection = new AfterExchange(rollback);
            options.AddInterceptors(injection);
            var definitions = new SqliteAdmissionDefinitions();
            var eventHost = new RootPublicEventHost(Kind, false);
            var scope = EmbeddedTenant.Bind(Tenant);
            KernelDb Open() => postgres ? KernelDb.ForPostgresParkedTimedJobsQualification(options.Options, eventHost)
                : KernelDb.ForSqliteRootRuntime(options.Options, definitions, StoreFormat.RootParkedTimedJobsQualification, eventHost);
            KernelDb OpenShipped() => postgres ? KernelDb.ForPostgresRootShipped(options.Options, eventHost)
                : KernelDb.ForSqliteRootRuntime(options.Options, definitions, StoreFormat.RootFailedDeliveryRecovery, eventHost);
            EfStore NewStore(Func<KernelDb> factory) => new(factory, postgres, fenceInBatch) { CommitSql = CommitSql.Owned };
            var store = NewStore(Open);
            var admission = new PostgresRootAdmission(Open, TimeSpan.Zero);
            var sqlite = new SqliteRootAdmission(Open, TimeSpan.Zero, definitions);
            await using (var db = Open())
            {
                if (postgres)
                {
                    Check(await PostgresFixtureDatabase.IsEmptyAsync(db, token), "PostgreSQL database starts empty");
                    await store.CreateAsync(1);
                    await store.InstallPreviewRootSchemaAsync(token);
                }
                else await ProductStore.InstallSqliteAsync(db, 1, token);
            }
            await RefuseIncompatibleAsync("empty");
            var spec = new StartSpec(Kind, "root");
            var root = postgres
                ? new Contract.ActorRef((await admission.AdmitAsync(Tenant, "root", spec, cancellationToken: token)).Reference)
                : (await sqlite.StartAsync(Tenant, "root", spec, null, null, token)).Actor!.Value;
            var probe = new Probe(false, "conversion", ct => ReadClockAsync(connection, postgres, ct));
            var transport = DispatchProxy.Create<IKernelStore, PostgresRootParkOpeningChecks.ObservedCommit>();
            var observed = (PostgresRootParkOpeningChecks.ObservedCommit)(object)transport;
            observed.Store = store;
            CommitBatch? replay = null;
            Physical? original = null;
            Physical? durable = null;
            observed.Write = async (batch, ct) =>
            {
                if (!batch.Turns.Any(turn => turn.FoundationParkedJob is not null)) return await store.CommitAsync(batch, ct);
                Check(replay is null, "one worker report reaches the fenced settlement writer");
                var job = batch.Turns.Single(turn => turn.FoundationParkedJob is not null);
                var outcome = job.FoundationParkedJob!.Completion;
                injection.Actor = job.Instance;
                try
                {
                    _ = await store.CommitAsync(batch, ct);
                    throw new InvalidOperationException("The selected exchange did not roll back.");
                }
                catch (Exception error) when (injection.RolledBack && error.ToString().Contains(rollback, StringComparison.Ordinal))
                {
                    Check(Footprint(await ReadAsync()) == Footprint(original!), "rollback leaves exact pair, references and Park");
                }

                var late = job with { FoundationParkedJob = job.FoundationParkedJob with
                    { Completion = outcome with { PublishedAt = outcome.Original.Read<JobTicket>().Deadline } } };
                var denied = batch with { Turns = batch.Turns.Select(turn => turn == job ? late : turn).ToArray() };
                Check(!(await store.CommitAsync(denied, ct)).Landed && Footprint(await ReadAsync()) == Footprint(original!),
                    "a report at the deadline is refused without writes");
                var landed = await store.CommitAsync(batch, ct);
                Check(landed.Landed, "the original pre-deadline report commits after rollback");
                replay = batch;
                durable = await ReadAsync();
                Check(Recorded(durable, 0) is { Result: "\"first-value\"", Error: null } && durable.Revision == original!.Revision &&
                    durable.ParkAt == original.ParkAt && durable.Protection is [var pin] && pin == durable.Timed.Single().Id,
                    "exact result and reference replace the pair without a checkpoint write");
                Check(!(await store.CommitAsync(batch, ct)).Landed && Footprint(await ReadAsync()) == Footprint(durable),
                    "duplicate settlement cannot exchange a recorded result");
                return landed;
            };

            long oldEpoch;
            await using (var worker = await TakeAsync(store, transport, "original", probe))
            {
                oldEpoch = worker.EpochOf(0);
                await DriveAsync(worker, () => Task.FromResult(probe.Entered.Task.IsCompletedSuccessfully));
                var admitted = postgres
                    ? await new PostgresRootIngress(admission, Kind).SendAsync(scope, new Contract.Target.Ref(root), "poison", "poison",
                        cancellationToken: token)
                    : await sqlite.SendAsync(scope.Tenant, root, "poison", "poison", null, null, null, token);
                Check(admitted.Outcome == Contract.AdmissionOutcome.Accepted, "poison admitted through ordinary ingress");
                await DriveAsync(worker, async () => (await ReadAsync()).ParkAt is not null);
                original = await ReadAsync();
                Check(original.Timed.Length == 2 && original.Protection.Length == 2, "Park keeps the protected pair");
                probe.Release.SetResult();
                await DriveAsync(worker, () => Task.FromResult(replay is not null));
            }
            await RefuseIncompatibleAsync("populated and reopened");
            var successor = NewStore(Open);
            var cold = new Probe(true, "conversion", ct => ReadClockAsync(connection, postgres, ct));
            await using var replacement = await TakeAsync(successor, successor, "replacement", cold);
            Check(replacement.EpochOf(0) > oldEpoch, "replacement owns a later epoch");
            Check(!(await successor.CommitAsync(replay!, token)).Landed && Footprint(await ReadAsync()) == Footprint(durable!) &&
                probe.Entries == 1 && probe.Results == 0 && cold.Entries == 0,
                "stale-owner settlement leaves the recorded result and checkpoint intact");
            return 0;

            Task<Physical> ReadAsync() => ReadStateAsync(connection, postgres, true, root, token);
            static string Footprint(Physical image) => JsonSerializer.Serialize(image with { Clock = 0 }, JsonOptions);

            async Task<Worker> TakeAsync(EfStore backing, IKernelStore writer, string node, Probe actor)
            {
                await backing.EnableRootSelfSendsAsync(token);
                await backing.EnableRootJobsAsync(token);
                await backing.EnableRootChildrenAsync(token);
                var roots = postgres ? backing.BindWorkerNode(actor.Withholds) : backing.BindSqliteWorkerNode(actor.Withholds);
                var adapter = new ActorAdapter(backing.WorkerHeaders(roots), actor, backing.RootSelfIssuer,
                    rootJobHandle: backing.RootJobHandle, rootTimedJobClock: backing.ReadRootTimedJobPublicationTimeAsync);
                var worker = new Worker(node, 0, writer, adapter, new WorkerOptions { Lease = lease, PassTurnBudget = 1 });
                if (await new DurableHost([worker]).ActivateAsync(0, token) == worker) return worker;
                await worker.DisposeAsync();
                throw new InvalidOperationException("The fixture must hold the only partition.");
            }

            async Task DriveAsync(Worker worker, Func<Task<bool>> condition)
            {
                while (!await condition())
                {
                    await worker.WokenAsync(null, token);
                    await worker.RunAsync(token);
                    if (!worker.Owns) throw new InvalidOperationException("The checked owner lost its fence.");
                    if (!await condition()) await Task.Delay(20, token);
                }
            }

            async Task RefuseIncompatibleAsync(string phase)
            {
                var old = NewStore(OpenShipped);
                var first = await CountsAsync();
                await Refuse(async () => { await old.ReadFirstRootAsync(Tenant, "root", token); });
                await Refuse(async () => { await old.NodeHeartbeatAsync("old-format", lease, lease, token); });
                Check(await CountsAsync() == first, $"the shipped-format reader and writer refuse the {phase} store before changing it");

                async Task<(int Instances, int Nodes, int Messages)> CountsAsync()
                {
                    await using var db = Open();
                    return (await db.Instances.CountAsync(token), await db.Nodes.CountAsync(token), await db.Messages.CountAsync(token));
                }
                static async Task Refuse(Func<Task> call)
                {
                    try { await call(); }
                    catch (StoreFormatException error) when (error.Message.StartsWith("Unsupported kernel store versions.", StringComparison.Ordinal))
                    {
                        return;
                    }
                    throw new InvalidOperationException("The shipped-format client did not refuse the qualified store.");
                }
            }
        }
        finally { directory?.Delete(recursive: true); }
    }

    private sealed class AfterExchange(string message) : DbCommandInterceptor
    {
        internal string? Actor { get; set; }
        internal bool RolledBack { get; private set; }

        public override async ValueTask<int> NonQueryExecutedAsync(DbCommand command, CommandExecutedEventData eventData, int result,
            CancellationToken cancellationToken = default)
        {
            if (Actor is not { } actor || !command.CommandText.Contains("INSERT INTO \"Messages\"", StringComparison.Ordinal) ||
                !command.Parameters.Cast<DbParameter>().Any(parameter => Equals(parameter.Value, Kinds.JobFinished))) return result;
            Actor = null;
            await using var probe = command.Connection!.CreateCommand();
            probe.Transaction = command.Transaction;
            probe.CommandText = """
                SELECT count(*) FROM "Messages" m JOIN "FoundationProtectedTimedJobs" p USING ("Id", "InboxScope")
                WHERE m."Target" = @actor AND m."InboxScope" = -7 AND m."Kind" = 'job-finished'
                    AND NOT EXISTS (SELECT 1 FROM "Messages" old WHERE old."Target" = @actor AND old."InboxScope" = -7
                        AND old."JobGeneration" = m."JobGeneration" AND old."Id" <> m."Id")
                """;
            var parameter = probe.CreateParameter();
            parameter.ParameterName = "actor";
            parameter.Value = actor;
            probe.Parameters.Add(parameter);
            Check(result == 1 && Convert.ToInt32(await probe.ExecuteScalarAsync(cancellationToken)) == 1,
                "the exchange and replacement reference are visible inside the fenced transaction before rollback");
            RolledBack = true;
            throw new InvalidOperationException(message);
        }
    }
}
