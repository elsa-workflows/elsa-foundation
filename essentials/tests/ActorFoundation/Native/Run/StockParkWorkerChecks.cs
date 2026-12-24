using System.Data;
using System.Data.Common;
using System.Text.Json;
using Elsa.ActorFoundation.Hosting;
using Kernel.Durable;
using Kernel.EntityFramework;
using Kernel.Foundation.Hosting;
using Kernel.Foundation.Postgres;
using Kernel.Foundation.Sqlite;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Npgsql;
using Contract = Kernel.Foundation.Contracts;

namespace Kernel.Native.Run;

internal static partial class StockParkWorkerChecks
{
    private const string Kind = "stock-park-worker-check";
    private const string Tenant = "stock-park";
    private const string JobKey = "one-work";
    private const string SiblingKey = "sibling-work";
    private const string JobEffect = "stable-fixture-key";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.General);

    internal static async Task<int> RunAsync(string provider, string stage, string scenario, string receipt)
    {
        bool postgres = provider == "postgres";
        bool reopen = stage == "reopen";
        bool qualify = scenario.StartsWith("qualified-", StringComparison.Ordinal);
        var test = qualify ? scenario["qualified-".Length..] : scenario;
        bool mixed = test == "mixed";
        bool error = test == "error";
        bool late = test == "late";
        bool shouldConvert = test is "conversion" or "sparse" or "mixed" or "error";
        bool early = test == "early";
        long generation = test == "sparse" ? 1 : 0;
        long nextGeneration = mixed ? 3 : test == "sparse" ? 2 : 1;
        if (!shouldConvert && !early && !late && test != "no-report") throw new ArgumentOutOfRangeException(nameof(scenario));
        var connectionString = postgres
            ? Environment.GetEnvironmentVariable("QA_STOCK_PARK_POSTGRES") ?? throw new InvalidOperationException("Set private fixture connection.")
            : new SqliteConnectionStringBuilder { DataSource = receipt + ".db", Mode = SqliteOpenMode.ReadOnly }.ToString();
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = budget.Token;
        var scope = EmbeddedTenant.Bind(Tenant);
        var node = "stock-park-" + Guid.NewGuid().ToString("N");
        Witness? saved = reopen ? JsonSerializer.Deserialize<Witness>(await File.ReadAllTextAsync(receipt + ".json", token), JsonOptions) : null;
        Contract.ActorRef? root = saved is null ? null : new Contract.ActorRef(saved.Actor);
        var probe = new Probe(reopen, test, ct => ReadClockAsync(connectionString, postgres, ct));
        bool Authorize(Contract.BoundScope bound, Contract.ActorRef actor, string operation) =>
            bound.Tenant == Tenant && !bound.IsHostIsolated && root == actor && operation == Contract.Kinds.Recover;
        ValueTask<bool> Protect(PendingRootStart pending, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            return ValueTask.FromResult(pending.Tenant == Tenant && pending.Type == Kind &&
                pending.TypeData is "root" or "neighbor" && PendingRootStart.OwnsIssuance(pending.Issuance));
        }

        IHostedService owner;
        IProtectedRootStarts starts;
        Contract.IIngress ingress;
        Contract.IActorReads reads;
        if (postgres)
        {
            var options = new DbContextOptionsBuilder<KernelDb>().UseNpgsql(connectionString).Options;
            KernelDb Open() => qualify ? PostgresPreviewHosting.CreateParkedTimedJobsQualificationContext(options, Kind)
                : PostgresPreviewHosting.CreateFailedDeliveryRecoveryContext(options, Kind, protectsStarts: true, publisherScope: null);
            if (qualify) await PostgresPreviewHosting.InstallParkedTimedJobsQualificationAsync(options, Kind, token);
            else
            {
                await using var db = Open();
                await ProductStore.PrepareAsync(db, token);
            }
            var requests = PostgresPreviewHosting.CreateRequestsWithRootStartProtection(Open, node, Kind, Protect);
            var foundation = await PostgresPreviewHosting.OpenFoundationWithOperatorsAsync(Open, Kind, Authorize, requests, cancellationToken: token);
            owner = new PostgresPreviewHostedService(Open, node, probe, Environment.FailFast, requests: requests);
            starts = requests.BindProtectedRootStarts(scope);
            ingress = foundation;
            reads = foundation;
        }
        else
        {
            var path = receipt + ".db";
            var foundation = qualify ? SqliteEmbeddedFoundation.ForParkedTimedJobsQualification(path, node, Kind, Protect)
                : SqliteEmbeddedFoundation.WithFailedDeliveryRecovery(path, node, Kind, Protect, publisherScope: null);
            if (qualify) await foundation.InstallShippedAsync(token);
            else await foundation.PrepareStoreAsync(ProductStore.MigrateSqliteAsync, token);
            owner = foundation.CreateHostedService(probe, Environment.FailFast);
            starts = foundation.BindProtectedRootStarts(scope);
            ingress = await foundation.OpenIngressWithOperatorsAsync(Authorize, token);
            reads = foundation.CreateReads();
        }
        await using var lifetime = (IAsyncDisposable)owner;
        await owner.StartAsync(token);
        try
        {
            if (!reopen)
            {
                var admission = await starts.StartAsync("root", new Contract.StartSpec(Kind, "root"), token);
                Check(admission is { Outcome: Contract.AdmissionOutcome.Accepted, Actor: not null }, $"protected creator {admission.Outcome} {admission.Reason}");
                root = admission.Actor!.Value;
                var entry = await probe.Entered.Task.WaitAsync(token);
                if (mixed) await probe.SiblingEntered.Task.WaitAsync(token);
                var issued = await ReadStateAsync(connectionString, postgres, qualify, root.Value, token);
                var sibling = issued.Timed.Where(row => row.Generation == 2).ToArray();
                var primary = issued.Timed.Where(row => row.Generation == generation).ToArray();
                Check(issued.Status == "Running" && primary.Length == 2 && issued.Timed.Length == (mixed ? 4 : 2) &&
                    primary.Single(row => row.Kind == Kinds.JobDeadline).Due == entry.Deadline,
                    $"the entered worker's committed generation-{generation} ticket and deadline exist");
                var original = issued.Timed;
                var poison = await ingress.SendAsync(scope, new Contract.Target.Ref(root.Value), "poison", "poison", cancellationToken: token);
                Check(poison.Outcome == Contract.AdmissionOutcome.Accepted, "independent poison is admitted by ordinary ingress");
                var park = await WaitStateAsync(state => state.ParkAt is not null);
                Check(park.State == issued.State && park.Jobs == issued.Jobs && park.Counter == nextGeneration &&
                    park.Timed.SequenceEqual(original) && probe.Entries == 1 && probe.Results == 0,
                    "Park keeps the committed checkpoint, ticket, generation and deadline");
                Check(park.Protection.Length == original.Length && park.Protection.SequenceEqual(original.Select(row => row.Id).Order(StringComparer.Ordinal)) &&
                    park.ParkProof is not null, "the current Park pins the exact pair through both protected references");
                long? reportAt = null;
                if (shouldConvert)
                {
                    probe.Release.TrySetResult();
                    var report = await probe.Returned.Task.WaitAsync(token);
                    Check(!report.Cancelled && park.Clock <= report.At && report.At + 5_000 < entry.Deadline,
                        "the entered worker reports well before the cutoff while Park is active");
                    reportAt = report.At;
                }
                var neighbor = await starts.StartAsync("neighbor", new Contract.StartSpec(Kind, "neighbor"), token);
                Check(neighbor is { Outcome: Contract.AdmissionOutcome.Accepted, Actor: not null }, "fresh protected neighbor admitted");
                while ((await reads.GetAsync(scope, neighbor.Actor!.Value, token))?.Header.Status != Contract.ActorStatus.Finished)
                    await Task.Delay(20, token);
                var neighborCheckpoint = await ReadStateAsync(connectionString, postgres, qualify, root.Value, token);
                Console.WriteLine($"clocks report={reportAt?.ToString() ?? "none"} neighbor={neighborCheckpoint.Clock} deadline={entry.Deadline}");
                Check(neighborCheckpoint.Clock < entry.Deadline, "the owner progresses the neighbor before the deadline");
                if (late)
                {
                    await SleepUntilAsync(entry.Deadline + 400, token);
                    probe.Release.TrySetResult();
                    var actual = await probe.Returned.Task.WaitAsync(token);
                    Check(actual.At >= entry.Deadline, "the entered worker actually returns after the persisted cutoff");
                    reportAt = actual.At;
                }
                var detectUntil = early || late ? park.Clock : entry.Deadline - 6_000;
                var after = await WaitStateAsync(state => Recorded(state, generation) is not null || state.Clock >= detectUntil);
                Describe("parked-commit-probe", after);
                var committed = Recorded(after, generation);
                Check(after.Revision == park.Revision && after.ParkAt == park.ParkAt && after.State == park.State &&
                    after.Jobs == park.Jobs && after.Counter == park.Counter && probe.Results == 0 && probe.Entries == 1,
                    "the Park and logical checkpoint stay unchanged without application");
                if (committed is { } recorded)
                {
                    Check(shouldConvert && IsTimely(recorded) && recorded.Key == JobKey &&
                        after.Timed.Length == original.Length - 1 && after.Protection.Length == original.Length - 1 &&
                        after.Protection.SequenceEqual(after.Timed.Select(row => row.Id).Order(StringComparer.Ordinal)) &&
                        after.Timed.Where(row => row.Generation == 2).SequenceEqual(sibling) && after.Clock < entry.Deadline,
                        "durable conversion consumes the pair and publishes one exact outcome before the deadline");
                    Console.WriteLine($"committedWhileParked=true sampledAt={after.Clock} deadline={entry.Deadline}");
                }
                else
                {
                    Check(after.Timed.SequenceEqual(original) && after.Protection.SequenceEqual(park.Protection) && after.ParkProof == park.ParkProof,
                        "without conversion the exact pair and Park protections remain");
                    Console.WriteLine($"committedWhileParked=false sampledAt={after.Clock} deadline={entry.Deadline}");
                }
                saved = new(root.Value.Id, after, entry.Deadline, reportAt, committed is not null);
                await File.WriteAllTextAsync(receipt + ".json", JsonSerializer.Serialize(saved, JsonOptions), token);
                return 0;
            }

            var reopened = await ReadStateAsync(connectionString, postgres, qualify, root!.Value, token);
            Check((late ? reopened.Clock > saved!.Deadline : reopened.Clock < saved!.Deadline) && reopened.Revision == saved.State.Revision &&
                reopened.Timed.SequenceEqual(saved.State.Timed) && reopened.Protection.SequenceEqual(saved.State.Protection) &&
                reopened.ParkProof == saved.State.ParkProof && reopened.ParkAt == saved.State.ParkAt,
                "fresh owner verifies the original physical outcome and Park before the deadline");
            Console.WriteLine($"clocks coldOwner={reopened.Clock} deadline={saved.Deadline}");
            if (!early) await SleepUntilAsync(saved.Deadline + 400, token);
            var loaded = await ReadStateAsync(connectionString, postgres, qualify, root.Value, token);
            Console.WriteLine($"clocks preResume={loaded.Clock} deadline={saved.Deadline} source=provider-clock unit=unix-ms");
            Check((early ? loaded.Clock < saved.Deadline : loaded.Clock > saved.Deadline) && loaded.Revision == saved.State.Revision &&
                loaded.Timed.SequenceEqual(saved.State.Timed) && loaded.Protection.SequenceEqual(saved.State.Protection) &&
                loaded.ParkProof == saved.State.ParkProof && loaded.ParkAt == saved.State.ParkAt && loaded.State == saved.State.State &&
                loaded.Jobs == saved.State.Jobs && probe.Entries == 0 && probe.Results == 0,
                $"the new owner still has the same parked rows {(early ? "before" : "after")} expiry, without entry or application");
            Describe("before-resume", loaded);
            var inspected = (Contract.IActorCommittedStateReads)reads;
            var parkedCheckpoint = await inspected.ReadCommittedStateAsync(scope, root.Value, token);
            Check(parkedCheckpoint is { Parked: true, State: not null } &&
                JsonSerializer.Deserialize<long>(parkedCheckpoint.State, JsonOptions) == saved!.Deadline,
                "public snapshot still contains the original waiting state");
            var view = await reads.GetAsync(scope, root.Value, token);
            Check(view is { Park: not null, Selection: not null, Header.Status: Contract.ActorStatus.Faulted }, "public reads offer exact Park selection");
            var mode = new Contract.OperatorCommand(view!.Selection, Mode: Contract.RecoverMode.Resume, ExpectedTarget: root.Value);
            var recover = await ingress.SendAsync(scope, new Contract.Target.Ref(root.Value), "resume", Contract.Kinds.Recover,
                JsonSerializer.Serialize(mode, JsonOptions), cancellationToken: token);
            Check(recover.Outcome == Contract.AdmissionOutcome.Accepted, $"public Resume admitted {recover.Outcome} {recover.Reason}");
            var app = await probe.Application.Task.WaitAsync(token);
            var settled = await ReadStateAsync(connectionString, postgres, qualify, root.Value, token);
            var retainedSibling = loaded.Timed.Where(row => row.Generation == 2).ToArray();
            Describe("settled-before-application", settled);
            Check(settled.Status == "Running" && settled.ParkAt is null && settled.State == loaded.State &&
                settled.Jobs == loaded.Jobs && settled.Counter == loaded.Counter &&
                settled.Timed.Length == (mixed ? 3 : 1) && Recorded(settled, generation) == app &&
                settled.Timed.Where(row => row.Generation == 2).SequenceEqual(retainedSibling),
                "settlement commits only an exact pending result; workflow state has not applied it");
            var pendingCheckpoint = await inspected.ReadCommittedStateAsync(scope, root.Value, token);
            Check(pendingCheckpoint is { Parked: false, Status: Contract.ActorStatus.Running } &&
                pendingCheckpoint.State == parkedCheckpoint!.State, "the public checkpoint still contains the old waiting state at settlement");
            if (probe.Entered.Task.IsCompletedSuccessfully)
                Check(probe.Entered.Task.Result.Deadline == saved!.Deadline, "any entry uses the same absolute deadline");
            probe.AllowApplication.TrySetResult();
            if (mixed)
            {
                var siblingDeadline = await probe.SiblingEntered.Task.WaitAsync(token);
                var applied = await WaitStateAsync(row => row.Jobs is not null &&
                    !row.Timed.Any(timed => timed.Generation == generation));
                Check(applied.Timed.SequenceEqual(retainedSibling) && siblingDeadline.Deadline ==
                    retainedSibling.Single(row => row.Kind == Kinds.JobDeadline).Due && probe.Results == 1,
                    "the surviving sibling keeps its original pair, deadline and generation through the first application");
                probe.SiblingRelease.TrySetResult();
            }
            var end = await WaitStateAsync(row => row.Status == "Finished");
            Describe("after-resume", end);
            Console.WriteLine($"outcome={app?.Error ?? app?.Result ?? "none"} freshProcess={reopen} localEntries={probe.Entries} actorApplications={probe.Results}");
            Check(app is { Key: JobKey } && end.Status == "Finished" && end.ParkAt is null &&
                end.Jobs is null && end.Counter == nextGeneration && end.Timed.Length == 0 && probe.Results == (mixed ? 2 : 1),
                "the original generation is applied exactly once and all timed rows are cleared");
            var committedState = await inspected.ReadCommittedStateAsync(scope, root.Value, token);
            Check(committedState is { Parked: false, Status: Contract.ActorStatus.Finished, State: not null },
                "public committed checkpoint is terminal");
            if (mixed)
            {
                var ordered = JsonSerializer.Deserialize<Contract.JobFinished[]>(committedState!.State!, JsonOptions);
                Check(ordered is [var first, { Key: SiblingKey, Error: null, Result: "\"sibling-value\"" }] && first == app,
                    "the terminal checkpoint contains both exact results in application order");
            }
            else
                Check(JsonSerializer.Deserialize<Contract.JobFinished>(committedState!.State!, JsonOptions) == app,
                    "the terminal checkpoint contains the winning result");
            Check(probe.Entries == (early ? 1 : 0) && end.Protection.Length == 0,
                early ? "unsettled work enters once on the new owner" : "no new worker entry or leftover protected timed references");
            var settledBeforeStop = saved!.Converted;
            var expected = settledBeforeStop ? IsTimely(app)
                : early ? app is { Error: null, Result: "\"cold-value\"" } : app is { Error: "timeout", Result: null };
            Check(expected, "Resume applies the exact durable winner, or the original deadline where there was no commit");
            foreach (var item in (await reads.TailAsync(scope, root.Value, cancellationToken: token)).Items)
            {
                if (item.Entry.Contains("fixture-applied", StringComparison.Ordinal) || item.Entry.Contains("recovered", StringComparison.Ordinal))
                    Console.WriteLine($"journal revision={item.Revision} {item.Entry}");
            }
            if (shouldConvert && !settledBeforeStop)
            {
                Console.WriteLine("RED: the timely report did not become a committed parked result before owner clear; the observed recovery applied timeout.");
                return 1;
            }
            return 0;

            async Task<Physical> WaitStateAsync(Func<Physical, bool> predicate)
            {
                while (true)
                {
                    var value = await ReadStateAsync(connectionString, postgres, qualify, root!.Value, token);
                    if (predicate(value)) return value;
                    await Task.Delay(25, token);
                }
            }
        }
        finally
        {
            if (reopen || shouldConvert || late) probe.Release.TrySetResult();
            if (reopen) probe.SiblingRelease.TrySetResult();
            probe.AllowApplication.TrySetResult();
            await owner.StopAsync(CancellationToken.None);
            if (!reopen && saved is not null)
            {
                if (!shouldConvert && !late) Check(!probe.Returned.Task.IsCompleted, "negative control cleared the owner before the entered worker could report");
                var stopped = await ReadStateAsync(connectionString, postgres, qualify, root!.Value, token);
                Console.WriteLine($"clocks ownerStopped={stopped.Clock} deadline={saved.Deadline} source=provider-clock unit=unix-ms");
                Check((late ? stopped.Clock > saved.Deadline : stopped.Clock < saved.Deadline) && stopped.Revision == saved.State.Revision && stopped.Timed.SequenceEqual(saved.State.Timed) &&
                    stopped.Protection.SequenceEqual(saved.State.Protection) && stopped.ParkProof == saved.State.ParkProof,
                    "clearing the first owner preserves the same durable footprint");
            }
        }

        bool IsTimely(Contract.JobFinished? outcome) => error
            ? outcome is { Error: "worker-fault", Result: null }
            : outcome is { Error: null, Result: "\"first-value\"" };
    }

    private static async Task<long> ReadClockAsync(string connectionString, bool postgres, CancellationToken token)
    {
        await using DbConnection db = postgres ? new NpgsqlConnection(connectionString) : new SqliteConnection(connectionString);
        await db.OpenAsync(token);
        await using var q = db.CreateCommand();
        q.CommandText = postgres ? "SELECT floor(extract(epoch from clock_timestamp()) * 1000)::bigint"
            : "SELECT CAST(unixepoch('subsec') * 1000 AS INTEGER)";
        return Convert.ToInt64(await q.ExecuteScalarAsync(token));
    }

    private static Contract.JobFinished? Recorded(Physical value, long generation)
    {
        if (value.Timed.SingleOrDefault(row => row.Generation == generation && row.Kind == Kinds.JobFinished)
            is not { Due: 0, Done: false, Payload: not null } result) return null;
        return JsonSerializer.Deserialize<Contract.JobFinished>(result.Payload!, JsonOptions);
    }

    private static async Task<Physical> ReadStateAsync(string connectionString, bool postgres, bool qualify, Contract.ActorRef actor, CancellationToken token)
    {
        await using DbConnection db = postgres ? new NpgsqlConnection(connectionString) : new SqliteConnection(connectionString);
        await db.OpenAsync(token);
        await using var snapshot = db is SqliteConnection sqlite
            ? (DbTransaction)sqlite.BeginTransaction(deferred: true)
            : await db.BeginTransactionAsync(IsolationLevel.RepeatableRead, token);
        await using var query = db.CreateCommand();
        query.Transaction = snapshot;
        query.CommandText = """SELECT "MessageProtocol" FROM "KernelStoreVersions" WHERE "Id" = 1""";
        if (Convert.ToInt32(await query.ExecuteScalarAsync(token)) != (qualify ? 147 : 42))
            throw new InvalidOperationException("Unexpected Park fixture protocol.");
        query.CommandText = postgres ? "SELECT floor(extract(epoch from clock_timestamp()) * 1000)::bigint"
            : "SELECT CAST(unixepoch('subsec') * 1000 AS INTEGER)";
        var clock = Convert.ToInt64(await query.ExecuteScalarAsync(token));
        query.CommandText = """
            SELECT "Id", "Status", "Revision", "State", "Jobs", "NextJobGeneration", "FoundationParkAt", "FoundationParkLiveJob"
            FROM "Instances" WHERE "FoundationTenant" = @tenant AND "FoundationReference" = @root
            """;
        Param(query, "tenant", Tenant);
        Param(query, "root", actor.Id);
        string id;
        string status;
        long revision, counter;
        string state;
        string? jobs;
        long? park;
        string? parkProof;
        await using (var read = await query.ExecuteReaderAsync(token))
        {
            if (!await read.ReadAsync(token)) return new(0, "unborn", "null", null, 0, null, [], clock, null, []);
            id = read.GetString(0);
            status = ((InstanceStatus)read.GetInt32(1)).ToString();
            revision = read.GetInt64(2);
            state = read.GetString(3);
            jobs = read.IsDBNull(4) ? null : read.GetString(4);
            counter = read.IsDBNull(5) ? 0 : read.GetInt64(5);
            park = read.IsDBNull(6) ? null : read.GetInt64(6);
            parkProof = read.IsDBNull(7) ? null : read.GetString(7);
        }
        query.Parameters.Clear();
        Param(query, "target", id);
        query.CommandText = """
            SELECT "Id", "Kind", "Seq", "JobGeneration", "Due", "Done", "Payload"
            FROM "Messages" WHERE "Target" = @target AND "InboxScope" = -7 ORDER BY "Seq"
            """;
        var timed = new List<Timed>();
        await using (var read = await query.ExecuteReaderAsync(token))
            while (await read.ReadAsync(token))
                timed.Add(new(read.GetString(0), read.GetString(1), read.GetInt64(2), read.GetInt64(3), read.GetInt64(4),
                    read.GetBoolean(5), read.IsDBNull(6) ? null : read.GetString(6)));
        query.CommandText = """SELECT "Id" FROM "FoundationProtectedTimedJobs" WHERE "Actor" = @target""";
        var protection = new List<string>();
        await using (var read = await query.ExecuteReaderAsync(token))
            while (await read.ReadAsync(token))
                protection.Add(read.GetString(0));
        return new(revision, status, state, jobs, counter, park, timed.ToArray(), clock, parkProof, protection.Order(StringComparer.Ordinal).ToArray());

        static void Param(DbCommand command, string name, string value)
        {
            var parameter = command.CreateParameter();
            parameter.ParameterName = name;
            parameter.Value = value;
            command.Parameters.Add(parameter);
        }
    }

    private static async Task SleepUntilAsync(long target, CancellationToken token)
    {
        while (DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() < target)
            await Task.Delay(30, token);
    }

    private static void Check(bool yes, string observation)
    {
        if (!yes) throw new InvalidOperationException(observation);
        Console.WriteLine("ok " + observation);
    }

    private static void Describe(string phase, Physical value) =>
        Console.WriteLine($"{phase} status={value.Status} revision={value.Revision} parked={value.ParkAt.HasValue} " +
            $"next={value.Counter} protected={value.Protection.Length} rows=[{string.Join(",", value.Timed.Select(row => $"{row.Kind}:g{row.Generation}:seq{row.Seq}:due{row.Due}:done{row.Done}"))}]");

    private sealed record Timed(string Id, string Kind, long Seq, long Generation, long Due, bool Done, string? Payload);
    private sealed record Physical(long Revision, string Status, string State, string? Jobs, long Counter, long? ParkAt, Timed[] Timed, long Clock, string? ParkProof, string[] Protection);
    private sealed record Witness(string Actor, Physical State, long Deadline, long? ReportAt, bool Converted);
    private sealed record WorkerEntry(long Deadline);
    private sealed record Report(long At, bool Cancelled);

    private sealed class Probe(bool reopened, string test, Func<CancellationToken, Task<long>> clock) : Contract.IActorType
    {
        private int entries;
        private int results;
        internal TaskCompletionSource<WorkerEntry> Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource<WorkerEntry> SiblingEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource SiblingRelease { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource<Report> Returned { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource<Contract.JobFinished> Application { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource AllowApplication { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal int Entries => Volatile.Read(ref entries);
        internal int Results => Volatile.Read(ref results);
        public string Type => Kind;
        public bool Withholds(Contract.ActorHeader header) => false;
        public long TerminalGrowth(Contract.ActorHeader header, string state) => 0;
        public bool ProtectsDeletion(Contract.ActorHeader header, string state, long now) => false;

        public Contract.RestorePlan RestoreWaits(Contract.ActorHeader header, string state)
        {
            var originalDeadline = JsonSerializer.Deserialize<long>(state, JsonOptions);
            var primary = new Contract.JobSpec(JobKey, JobEffect) { Deadline = originalDeadline };
            return test == "mixed"
                ? new([], [primary, new Contract.JobSpec(SiblingKey, JobEffect) { Deadline = originalDeadline + 30_000 }], [])
                : new([], [primary], []);
        }

        public async ValueTask<object?> ExecuteJobAsync(Contract.IJob job, CancellationToken cancellationToken)
        {
            Check((job.Key == JobKey || test == "mixed" && job.Key == SiblingKey) && job.Arguments == JobEffect && job.Deadline.HasValue,
                "worker receives stable key, recipe and original deadline");
            if (job.Key == SiblingKey)
            {
                Check(SiblingEntered.TrySetResult(new(job.Deadline!.Value)), "sibling enters once per owner");
                await SiblingRelease.Task.WaitAsync(cancellationToken);
                return "sibling-value";
            }
            Interlocked.Increment(ref entries);
            Entered.TrySetResult(new(job.Deadline!.Value));
            Console.WriteLine($"worker-entered deadline={job.Deadline} attempt={job.AttemptNumber}");
            if (!reopened) await Release.Task.WaitAsync(test == "late" ? CancellationToken.None : cancellationToken);
            Returned.TrySetResult(new(await clock(test == "late" ? CancellationToken.None : cancellationToken), cancellationToken.IsCancellationRequested));
            if (!reopened && test == "error") throw new InvalidOperationException("worker-fault");
            return reopened ? "cold-value" : "first-value";
        }

        public async ValueTask TurnAsync(Contract.IActorTurn turn, CancellationToken cancellationToken)
        {
            foreach (var input in turn.Inbox)
            {
                if (input.Kind == Contract.Kinds.Start && turn.Header.TypeData == "neighbor")
                    turn.End(Contract.ActorStatus.Finished);
                else if (input.Kind == Contract.Kinds.Start)
                {
                    var timeout = TimeSpan.FromSeconds(20);
                    if (test == "sparse") turn.StartJob("withdrawn", JobEffect, timeout);
                    turn.StartJob(JobKey, JobEffect, timeout);
                    if (test == "mixed") turn.StartJob("withdrawn", JobEffect, timeout);
                    if (test == "mixed") turn.StartJob(SiblingKey, JobEffect, TimeSpan.FromSeconds(50));
                    if (test is "sparse" or "mixed") turn.CancelJob("withdrawn");
                    turn.State = JsonSerializer.Serialize(turn.Now + (long)timeout.TotalMilliseconds, JsonOptions);
                }
                else if (input.Kind == "poison")
                    throw new InvalidOperationException("independent poison");
                else if (input.Kind == Contract.Kinds.JobFinished)
                {
                    var result = JsonSerializer.Deserialize<Contract.JobFinished>(input.Payload!, JsonOptions)!;
                    Interlocked.Increment(ref results);
                    Application.TrySetResult(result);
                    await AllowApplication.Task.WaitAsync(cancellationToken);
                    turn.Record("fixture-applied");
                    if (test == "mixed" && result.Key == JobKey)
                    {
                        turn.State = JsonSerializer.Serialize(result, JsonOptions);
                        continue;
                    }
                    if (test == "mixed")
                    {
                        var first = JsonSerializer.Deserialize<Contract.JobFinished>(turn.State, JsonOptions);
                        turn.State = JsonSerializer.Serialize(new[] { first, result }, JsonOptions);
                    }
                    else turn.State = JsonSerializer.Serialize(result, JsonOptions);
                    turn.End(Contract.ActorStatus.Finished);
                }
            }
        }
    }
}
