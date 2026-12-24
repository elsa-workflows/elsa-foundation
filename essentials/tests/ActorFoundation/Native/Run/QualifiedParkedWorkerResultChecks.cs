using System.Diagnostics;
using Kernel.Durable;
using Kernel.EntityFramework;
using Kernel.Foundation.Postgres;
using Kernel.Foundation.Sqlite;
using Kernel.Runtime.Hosting;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Contract = Kernel.Foundation.Contracts;
using Grant = Kernel.Durable.WorkerJobGrant;
using Identity = Kernel.Durable.WorkerJobIdentity;

namespace Kernel.Native.Run;

internal static class QualifiedParkedWorkerResultChecks
{
    private const string Kind = "profile148-park-fixture";
    private const string Tenant = "profile148-park-fixture";
    private const string A = "older-job";
    private const string B = "reporting-job";
    private const string JournalMarker = "profile148-b-applied";

    internal static async Task<int> RunAsync(bool postgres, bool inBatch, string scenario)
    {
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = budget.Token;
        var directory = postgres ? null : Directory.CreateTempSubdirectory("profile148-park-");
        try
        {
            var path = directory is null ? null : Path.Combine(directory.FullName, "actor.db");
            var options = new DbContextOptionsBuilder<KernelDb>();
            if (postgres) options.UseNpgsql(Environment.GetEnvironmentVariable("KERNEL_PREVIEW_POSTGRES")
                ?? throw new InvalidOperationException("Set a fresh private PostgreSQL fixture database."));
            else options.UseSqlite(new SqliteConnectionStringBuilder { DataSource = path, ForeignKeys = true, Pooling = false }.ToString());

            var definitions = new SqliteAdmissionDefinitions();
            var eventHost = new RootPublicEventHost(Kind, false);
            var format = StoreFormat.RootWorkerAssignmentsQualification;
            KernelDb Open() => postgres ? KernelDb.ForPostgresWorkerAssignmentsQualification(options.Options, eventHost)
                : KernelDb.ForSqliteRootRuntime(options.Options, definitions, format, eventHost);
            var store = new EfStore(Open, postgres, inBatch) { CommitSql = CommitSql.Owned };
            await using (var db = Open())
            {
                if (postgres)
                {
                    Check(await PostgresFixtureDatabase.IsEmptyAsync(db, token), "PostgreSQL starts empty");
                    await store.CreateAsync(1);
                    await store.InstallPreviewRootSchemaAsync(token);
                }
                else await ProductStore.InstallSqliteAsync(db, 1, token);

                Check(await db.Database.SqlQueryRaw<int>(
                        """SELECT "MessageProtocol" AS "Value" FROM "KernelStoreVersions" WHERE "Id" = 1""").SingleAsync(token) == 154,
                    "the physical store uses private profile 154");
            }

            var pg = new PostgresRootAdmission(Open, TimeSpan.FromMinutes(1));
            var sqlite = new SqliteRootAdmission(Open, TimeSpan.FromMinutes(1), definitions);
            var scope = EmbeddedTenant.Bind(Tenant);
            var initial = new StartSpec(Kind, scenario);
            var target = postgres ? new Contract.ActorRef((await pg.AdmitAsync(Tenant, "start", initial, cancellationToken: token)).Reference)
                : (await sqlite.StartAsync(Tenant, "start", initial, null, null, token)).Actor!.Value;
            var firstActor = new ProbeActor();
            var firstBinding = new QualifiedWorkerResults();
            var first = await StartAsync("park-first", firstActor, firstBinding);
            await using var firstRuntime = first.Node;
            await UntilAsync(first.Node, async () => await RootAsync() is { Revision: 1, Status: InstanceStatus.Running });
            var root = (await RootAsync())!;
            var a = await GrantAsync(root, A, 0, scenario == "expiry" ? 5 : 45);
            var b = await GrantAsync(root, B, 1, 45);
            var aEntry = await store.TryEnterWorkerJobAsync(a, token);
            var bEntry = await store.TryEnterWorkerJobAsync(b, token);
            Check(aEntry is not null && bEntry is not null && b.Deadline > bEntry && a.Deadline > b.Deadline &&
                  a.Origin == b.Origin && a.Slot != b.Slot, "two distinct committed grants enter on one actual root before either reports");
            var value = new JobFinished(B, Json.Write("timely-B"), null);
            if (scenario == "staged")
                Check(await store.StageWorkerCompletionAsync(b, value, token) == StageWorkerCompletion.Staged,
                    "B stages its result while Running before the owner can apply it");
            if (scenario == "broken-result") return await CheckBrokenResultAsync();
            var before = await SnapshotAsync(a, b);

            var poison = await first.Ingress.SendAsync(scope, new Contract.Target.Ref(target), "park-actor", "poison", cancellationToken: token);
            Check(poison.Outcome == Contract.AdmissionOutcome.Accepted, "ordinary unrelated input is accepted and induces Park");
            await UntilAsync(first.Node, async () => await RootAsync() is { ParkAt: not null });
            var parked = await SnapshotAsync(a, b);
            Check(parked.Root is { Status: InstanceStatus.Faulted, ParkAt: not null } &&
                parked.Root.State == before.Root.State && parked.Root.Jobs == before.Root.Jobs &&
                parked.A == before.A && parked.B == before.B && parked.Rows.SequenceEqual(before.Rows) &&
                ProtectedExactly(parked) && parked.Rows.Length == 4 &&
                firstActor.Entries == 0 && firstActor.Applications == 0, "Park preserves both original generations, grants and four exact protected rows");
            Describe("parked", parked);

            if (scenario == "renewal")
            {
                Check(await ClockAsync() < a.LeaseUntil, "the first lease still holds");
                var renewed = await store.TryRenewWorkerGrantAsync(a, TimeSpan.FromMinutes(1), token);
                Check(renewed?.LeaseUntil > a.LeaseUntil &&
                    await store.StageWorkerCompletionAsync(b, value, token) == StageWorkerCompletion.Staged,
                    "jobs that have started keep their grants and save their results while their workflow is parked");
                var unchanged = await SnapshotAsync(a, b);
                Check(SamePark(parked, unchanged) && unchanged.A == (parked.A with { LeaseUntil = renewed!.LeaseUntil }) && unchanged.B == parked.B &&
                    unchanged.Rows.SequenceEqual(parked.Rows) && unchanged.Protected.SequenceEqual(parked.Protected),
                    "the renewal preserves both parked slots and protected pairs");
                await first.Node.StopAsync(token);
                return 0;
            }

            var retention = TimeSpan.FromSeconds(scenario == "receipt-expiry" ? 1 : 45);

            if (scenario == "expiry")
            {
                Check(await ClockAsync() < a.LeaseUntil && !await store.TryExpireWorkerGrantAsync(a, token),
                    "the exact parked entry cannot expire early");
                await PassTimeAsync(a.LeaseUntil);
                var expiryAt = await ClockAsync();
                var expired = await store.TryExpireWorkerGrantAsync(a, token);
                var expiry = await SnapshotAsync(a, b);
                Console.WriteLine($"expiry at={expiryAt} leaseUntil={a.LeaseUntil} freed={expired} slots={expiry.A.Slot},{expiry.B.Slot}");
                Check(expiryAt < b.Deadline && SamePark(parked, expiry) &&
                    expiry.Rows.SequenceEqual(parked.Rows) && expiry.Protected.SequenceEqual(parked.Protected) &&
                    expiry.B == parked.B && (expired ? expiry.A is { Slot: null, LeaseUntil: null, EnteredAt: null } : expiry.A == parked.A),
                    "expiration leaves the parked checkpoint, raw pairs and unrelated B unchanged");
                await first.Node.StopAsync(token);
                Check(expired && !await store.TryExpireWorkerGrantAsync(a, token) &&
                    await store.TryGrantWorkerJobAsync(a.Job, "not-while-parked", 2, TimeSpan.FromSeconds(20), token) is null &&
                    await store.TryEnterWorkerJobAsync(a, token) is null,
                    "expired parked assignment releases its slot once while new grants and entry remain withheld");
                return 0;
            }

            if (scenario == "late") await PassTimeAsync(b.Deadline);
            var sendClock = await ClockAsync();
            Check(scenario == "late" ? sendClock > b.Deadline && b.LeaseUntil == b.Deadline : sendClock + 2500 < b.Deadline,
                scenario == "late" ? "provider clock is past B's original deadline, which also caps the lease" :
                "the result is submitted with more than 2.5 seconds before the stored deadline");
            var sentGrant = scenario == "stale" ? b with { Attempt = b.Attempt + "-stale" } : b;
            using var cut = scenario is "rollback" or "lost-ack" ? new CommitCut(scenario == "lost-ack") : null;
            WorkerResultDisposition? disposition = null;
            try
            {
                if (scenario == "staged")
                {
                    var page = await store.ReadStagedWorkerCompletionsAsync(Tenant, b.Job.Partition, null, 1, token);
                    Check(page.Grants.SequenceEqual([b]) && page.Next == b.Job, "the owner discovers B across Park");
                    Check(await firstBinding.AcceptStagedAsync(a, retention, token) == WorkerResultDisposition.Refused,
                        "the unstaged sibling cannot exchange its protected pair");
                    disposition = await firstBinding.AcceptStagedAsync(page.Grants.Single(), retention, token);
                }
                else disposition = await firstBinding.SubmitAsync(sentGrant, value, retention, token);
            }
            catch (StoreException error) when (cut is { Reached: true } && error.Failure == Failure.Unknown && error.Message == CommitCut.Injected)
            {
                Check(scenario is "rollback" or "lost-ack", "the staged exchange hit the independent transaction fault cut");
            }
            var after = await SnapshotAsync(a, b);
            Console.WriteLine($"submit scenario={scenario} providerAt={sendClock} before={b.Deadline} settledAt={after.Clock} disposition={disposition}");
            Describe("after-first-report", after);
            Check(SamePark(parked, after) && firstActor.Applications == 0 && firstActor.Entries == 0 && after.A == parked.A &&
                after.Rows.Where(row => row.Generation == 0).SequenceEqual(parked.Rows.Where(row => row.Generation == 0)),
                "submission never applies a value in Park and preserves the exact original A rows and slot");
            if (cut is not null) Check(cut.Reached && disposition is null, "the fenced provider transaction signals uncertainty at the requested cut");
            var accepted = disposition == WorkerResultDisposition.Accepted || scenario == "lost-ack";
            if (accepted)
                Check(scenario is "timely" or "staged" or "lost-ack" or "receipt-expiry" && after.Clock < b.Deadline &&
                    after.B is { Slot: null, LeaseUntil: null, ReceiptUntil: not null, Receipt: not null } &&
                    after.Rows is [_, _, { Generation: 1, Kind: Kinds.JobFinished, Due: 0, Payload: not null } recorded] &&
                    Json.Read<JobFinished>(recorded.Payload) == value && ProtectedExactly(after),
                    "one exact B result and receipt replace only B's protected pair and release only B's slot before the deadline");
            else
                Check((disposition == WorkerResultDisposition.Refused || scenario == "rollback") && after.B == parked.B && after.Rows.SequenceEqual(parked.Rows) &&
                    after.Protected.SequenceEqual(parked.Protected),
                    "refusal leaves both protected pairs and active slots intact with no B receipt");

            if (scenario is "late" or "stale" or "rollback")
            {
                Check(!accepted, "the distinct late or stale report cannot acquire a receipt");
                await first.Node.StopAsync(token);
                return 0;
            }

            Check(after.Clock < b.Deadline, "the actual timely disposition is observed before the original cutoff");
            if (scenario == "staged")
                Check(await firstBinding.AcceptStagedAsync(b, retention, token) == WorkerResultDisposition.AlreadyAccepted &&
                    (await store.ReadStagedWorkerCompletionsAsync(Tenant, b.Job.Partition, null, 1, token)) is { Grants.Length: 0, Next: null },
                    "repeating the reference observes the receipt and discovery is empty");
            if (scenario == "receipt-expiry")
            {
                await PassTimeAsync(after.B.ReceiptUntil!.Value);
                Check(await firstBinding.SubmitAsync(b, value, retention, token) == WorkerResultDisposition.Refused &&
                    await store.ForgetExpiredWorkerResultAsync(b.Job, token) && !await store.ForgetExpiredWorkerResultAsync(b.Job, token),
                    "the expired receipt refuses before cleanup and can be removed exactly once");
                var cleaned = await SnapshotAsync(a, b);
                Check(SamePark(after, cleaned) && cleaned.Rows.SequenceEqual(after.Rows) && cleaned.Protected.SequenceEqual(after.Protected) &&
                    cleaned.A == after.A && cleaned.B == Assignment.Missing, "receipt cleanup never removes the protected pending result");
                after = cleaned;
            }
            var firstEpoch = await EpochAsync();
            await first.Node.StopAsync(token);
            Check(await ClockAsync() < b.Deadline &&
                await firstBinding.SubmitAsync(b, value, retention, token) == WorkerResultDisposition.Refused,
                "the first owner is stopped before deadline and its old binding refuses");
            var nextActor = new ProbeActor();
            var nextBinding = new QualifiedWorkerResults();
            var next = await StartAsync("park-next", nextActor, nextBinding);
            await using var nextRuntime = next.Node;
            await UntilAsync(next.Node, () => Task.FromResult(next.Node.Runtime.Owns(a.Job.Partition)));
            Check(await EpochAsync() > firstEpoch, "the cold provider reopen acquires a higher owner epoch");
            await PassTimeAsync(b.Deadline);
            var cold = await SnapshotAsync(a, b);
            Describe("cold-after-deadline", cold);
            Check(SamePark(after, cold) && cold.Rows.SequenceEqual(after.Rows) && cold.Protected.SequenceEqual(after.Protected) &&
                cold.A == after.A && cold.B == after.B && nextActor.Applications == 0 && nextActor.Entries == 0,
                "cold reopen preserves the exact disposition, assignment records and protected rows past the original deadline");
            var replay = await nextBinding.SubmitAsync(b, value, retention, token);
            Check(replay == (accepted && scenario != "receipt-expiry" ? WorkerResultDisposition.AlreadyAccepted : WorkerResultDisposition.Refused),
                $"cold replay sees the actual first durable disposition ({replay})");
            Check(await store.TryEnterWorkerJobAsync(a, token) is null && await store.TryEnterWorkerJobAsync(b, token) is null,
                "neither original entry can re-enter while parked");

            var view = await next.Reads.GetAsync(scope, target, token);
            Check(view is { Park: not null, Selection: not null }, "public reads offer an exact Park selection after cold reopen");
            var command = new Contract.OperatorCommand(view!.Selection, Mode: Contract.RecoverMode.Resume, ExpectedTarget: target);
            var recovery = await next.Ingress.SendAsync(scope, new Contract.Target.Ref(target), "resume-once", Contract.Kinds.Recover, Json.Write(command),
                cancellationToken: token);
            Check(recovery.Outcome == Contract.AdmissionOutcome.Accepted, "authorized Resume targets the exact parked actor");
            await UntilAsync(next.Node, async () => await RootAsync() is { Status: InstanceStatus.Running, State: { } state } &&
                Json.Read<State>(state).Applied is not null);
            var applied = await SnapshotAsync(a, b);
            var winner = Json.Read<State>(applied.Root.State!).Applied;
            var journal = await next.Reads.TailAsync(scope, target, cancellationToken: token);
            Describe("recover-applied", applied);
            Console.WriteLine($"recovery value={winner?.Result ?? "none"} error={winner?.Error ?? "none"} bRecordPresent={applied.B != Assignment.Missing} aSlot={applied.A.Slot}");
            Check((accepted ? winner == value : winner is { Key: B, Result: null, Error: "timeout" }) &&
                applied.Rows.Where(row => row.Generation == 0).Select(row => (row.Id, row.Kind, row.Seq, row.Due, row.Payload))
                    .SequenceEqual(after.Rows.Where(row => row.Generation == 0).Select(row => (row.Id, row.Kind, row.Seq, row.Due, row.Payload))) &&
                !applied.Rows.Any(row => row.Generation == 1) && applied.A == after.A && nextActor.Entries == 0 &&
                nextActor.Applications == 1 && journal.Items.Count(entry => entry.Entry.Contains(JournalMarker, StringComparison.Ordinal)) == 1,
                "Recover applies the actual durable winner exactly once, with no B re-entry or stale timed rows, and leaves A intact");
            await next.Node.StopAsync(token);
            Check(accepted, "the timely result must be committed while parked and win over its original deadline");
            return 0;

            bool Authorize(Contract.BoundScope bound, Contract.ActorRef actor, string operation) =>
                bound.Tenant == Tenant && actor == target && operation == Contract.Kinds.Recover;

            async Task<(RuntimeNode Node, Contract.IIngress Ingress, Contract.IActorReads Reads)> StartAsync(
                string name, ProbeActor actor, QualifiedWorkerResults binding)
            {
                var loop = new LoopOptions { PollInterval = TimeSpan.FromMilliseconds(150), BalanceEvery = TimeSpan.FromMilliseconds(350) };
                static void Hung(string message) => throw new InvalidOperationException(message);
                if (postgres)
                {
                    var requests = PostgresPreviewHosting.CreateRequests(Open, name, Kind);
                    var ingress = await PostgresPreviewHosting.OpenFoundationWithOperatorsAsync(Open, Kind, Authorize, requests, cancellationToken: token);
                    var node = await PostgresPreviewHosting.StartAsync(Open, name, actor, Hung, loop, token, onFault: null,
                        replies: requests, fenceInBatch: inBatch, workerResults: binding);
                    return (node, ingress, ingress);
                }
                else
                {
                    var requests = SqliteEmbeddedHosting.CreateRequests(path!, name, Kind, qualificationFormat: format);
                    var ingress = await SqliteEmbeddedHosting.OpenFoundationWithOperatorsAsync(path!, Kind, Authorize, requests, token);
                    var node = await SqliteEmbeddedHosting.StartFoundationAsync(path!, name, actor, Hung, loop, inBatch, token, null,
                        requests, workerResults: binding);
                    return (node, ingress, SqliteEmbeddedHosting.CreateFoundationReads(path!, qualificationFormat: format));
                }
            }

            // Applying B's result parks the actor while A still runs. A goes on, and Recover drops only B's result.
            async Task<int> CheckBrokenResultAsync()
            {
                firstActor.Breaks = B;
                Check(await firstBinding.SubmitAsync(b, value, TimeSpan.FromSeconds(45), token) == WorkerResultDisposition.Accepted,
                    "the owner accepts B's result");
                await UntilAsync(first.Node, async () => await RootAsync() is { ParkAt: not null });
                var broken = await SnapshotAsync(a, b);
                Describe("broken", broken);
                Check(broken.Rows is [{ Generation: 0 }, { Generation: 0 }] && ProtectedExactly(broken) && broken.A.Slot == a.Slot,
                    "the Park protects the ticket and deadline of the job that still runs");
                Check(await store.TryRenewWorkerGrantAsync(a, TimeSpan.FromSeconds(45), token) is not null &&
                    await firstBinding.SubmitAsync(a, new(A, Json.Write("value-A"), null), TimeSpan.FromSeconds(45), token) == WorkerResultDisposition.Accepted,
                    "the running job keeps its grant and saves its result in the Park");
                var saved = await SnapshotAsync(a, b);
                Check(SamePark(broken, saved) && saved.Rows is [{ Generation: 0, Kind: Kinds.JobFinished }] && ProtectedExactly(saved) &&
                    firstActor.Applications == 0, "the saved result waits for the Park to end");

                var selection = (await first.Reads.GetAsync(scope, target, token))!.Selection;
                await first.Ingress.SendAsync(scope, new Contract.Target.Ref(target), "resume-broken", Contract.Kinds.Recover,
                    Json.Write(new Contract.OperatorCommand(selection, Mode: Contract.RecoverMode.Resume, ExpectedTarget: target)), cancellationToken: token);
                await UntilAsync(first.Node, async () => await RootAsync() is { State: { } state } && Json.Read<State>(state).Applied is not null);
                var recovered = await SnapshotAsync(a, b);
                Describe("recovered", recovered);
                Check(recovered.Root is { Status: InstanceStatus.Running, ParkAt: null, Jobs: null } && recovered.Rows.Length == 0 &&
                    recovered.Protected.Length == 0 && firstActor.Applications == 1 &&
                    Json.Read<State>(recovered.Root.State!).Applied is { Key: A }, "Recover applies A's result once and drops B's broken result");
                await first.Node.StopAsync(token);
                return 0;
            }

            Task<EfStore.RootImage?> RootAsync() => store.ReadFirstRootAsync(Tenant, target.Id, token);
            async Task<long> ClockAsync()
            {
                await using var clockDb = Open();
                return await RootSelfStatements.For(clockDb).ReadTimedJobClockAsync(clockDb, token);
            }

            async Task UntilAsync(RuntimeNode node, Func<Task<bool>> condition)
            {
                while (!await condition())
                {
                    if (node.LastError is Exception failure) throw new InvalidOperationException("The private binding host reported an error.", failure);
                    await Task.Delay(20, token);
                }
            }

            async Task PassTimeAsync(long cutoff)
            {
                while (await ClockAsync() <= cutoff) await Task.Delay(20, token);
            }

            async Task<long> EpochAsync()
            {
                await using var db = Open();
                return (await db.Partitions.AsNoTracking().SingleAsync(token)).Epoch;
            }

            async Task<Grant> GrantAsync(EfStore.RootImage active, string key, long generation, int seconds)
            {
                var identity = new Identity(Tenant, 0, active.Actor.Id, active.Actor.Creation, key, generation);
                return await store.TryGrantWorkerJobAsync(identity, "qa-" + key, 2, TimeSpan.FromSeconds(seconds), token)
                    ?? throw new InvalidOperationException("The original queued job needed exactly one grant.");
            }

            async Task<Observation> SnapshotAsync(Grant a, Grant b)
            {
                var image = await RootAsync() ?? throw new InvalidOperationException("The committed target disappeared.");
                await using var db = Open();
                var rows = await db.Database.SqlQuery<Timed>($"""
                    SELECT "Id", "Kind", "Seq", "JobGeneration" AS "Generation", "Due", "Payload"
                    FROM "Messages"
                    WHERE "Target" = {a.Job.Actor} AND "Partition" = {a.Job.Partition} AND "InboxScope" = {EfStore.RootTimedJobScope} AND NOT "Done"
                    ORDER BY "Seq"
                    """).ToArrayAsync(token);
                var references = await db.Database.SqlQuery<string>($"""
                    SELECT "Id" AS "Value" FROM "FoundationProtectedTimedJobs" WHERE "Actor" = {a.Job.Actor}
                    """).ToArrayAsync(token);
                var assignments = await db.Database.SqlQuery<AssignmentRead>($"""
                    SELECT "Generation", "Slot", "Worker", "Attempt", "AttemptNumber", "LeaseUntil", "EnteredAt", "Deadline", "ReceiptUntil", "ReceiptResult"
                    FROM "FoundationWorkerAssignments"
                    WHERE "Tenant" = {Tenant} AND "Actor" = {a.Job.Actor} AND "Partition" = {a.Job.Partition} AND "Creation" = {a.Job.Creation}
                    """).ToArrayAsync(token);
                return new(image, rows, references.Order(StringComparer.Ordinal).ToArray(),
                    Find(a.Job.Generation), Find(b.Job.Generation), await ClockAsync());

                Assignment Find(long generation) => assignments.SingleOrDefault(x => x.Generation == generation) is { } row
                    ? new(row.Slot, row.Worker, row.Attempt, row.AttemptNumber, row.LeaseUntil, row.EnteredAt, row.Deadline,
                        row.ReceiptUntil, row.ReceiptResult is null ? null : Convert.ToHexString(row.ReceiptResult))
                    : Assignment.Missing;
            }
        }
        finally
        {
            directory?.Delete(recursive: true);
        }
    }

    private static bool SamePark(Observation expected, Observation actual) =>
        actual.Root.Actor == expected.Root.Actor && actual.Root.Status == expected.Root.Status &&
        actual.Root.ParkAt == expected.Root.ParkAt && actual.Root.Revision == expected.Root.Revision &&
        actual.Root.State == expected.Root.State && actual.Root.Jobs == expected.Root.Jobs;
    private static bool ProtectedExactly(Observation snapshot) =>
        snapshot.Protected.SequenceEqual(snapshot.Rows.Select(row => row.Id).Order(StringComparer.Ordinal));
    private static void Check(bool success, string detail)
    {
        if (!success) throw new InvalidOperationException(detail);
        Console.WriteLine("ok " + detail);
    }
    private static void Describe(string phase, Observation value) =>
        Console.WriteLine($"{phase} now={value.Clock} revision={value.Root.Revision} status={value.Root.Status} parked={value.Root.ParkAt.HasValue} " +
            $"slots={value.A.Slot},{value.B.Slot} receiptB={value.B.ReceiptUntil.HasValue} protection={value.Protected.Length} " +
            $"rows={string.Join(",", value.Rows.Select(row => $"{row.Kind}:g{row.Generation}:seq{row.Seq}:due{row.Due}"))}");

    private sealed record Observation(EfStore.RootImage Root, Timed[] Rows, string[] Protected, Assignment A, Assignment B, long Clock);
    private sealed record Timed(string Id, string Kind, long Seq, long Generation, long Due, string? Payload);
    private sealed record AssignmentRead(long Generation, int? Slot, string? Worker, string? Attempt, int AttemptNumber,
        long? LeaseUntil, long? EnteredAt, long Deadline, long? ReceiptUntil, byte[]? ReceiptResult);
    private sealed record Assignment(int? Slot, string? Worker, string? Attempt, int AttemptNumber,
        long? LeaseUntil, long? EnteredAt, long Deadline, long? ReceiptUntil, string? Receipt)
    {
        internal static Assignment Missing { get; } = new(null, null, null, 0, null, null, 0, null, null);
    }

    private sealed class CommitCut : IObserver<DiagnosticListener>, IObserver<KeyValuePair<string, object?>>, IDisposable
    {
        internal const string Injected = "Interrupt the qualified parked result transaction.";
        private readonly bool _afterCommit;
        private readonly IDisposable _all;
        private readonly List<IDisposable> _listeners = [];
        private Guid? _transaction;
        private int _reached;

        internal CommitCut(bool afterCommit)
        {
            _afterCommit = afterCommit;
            _all = DiagnosticListener.AllListeners.Subscribe(this);
        }

        internal bool Reached => Volatile.Read(ref _reached) != 0;

        public void OnNext(DiagnosticListener listener)
        {
            if (listener.Name == "Microsoft.EntityFrameworkCore")
                lock (_listeners)
                    _listeners.Add(listener.Subscribe(this, name => name == RelationalEventId.CommandExecuting.Name ||
                        name == RelationalEventId.TransactionCommitting.Name || name == RelationalEventId.TransactionCommitted.Name));
        }

        public void OnNext(KeyValuePair<string, object?> entry)
        {
            if (entry.Value is CommandEventData { Context: KernelDb { UsesRootWorkerAssignments: true } db } command &&
                command.Command.CommandText.Contains("""UPDATE "FoundationWorkerAssignments" SET "Slot" = NULL""", StringComparison.Ordinal) &&
                command.Command.CommandText.Contains("ReceiptResult", StringComparison.Ordinal))
                _transaction = db.Database.CurrentTransaction?.TransactionId;

            var boundary = _afterCommit ? RelationalEventId.TransactionCommitted : RelationalEventId.TransactionCommitting;
            if (entry.Key == boundary.Name && entry.Value is TransactionEventData transaction &&
                transaction.TransactionId == _transaction && Interlocked.Exchange(ref _reached, 1) == 0)
                throw new StoreException(Failure.Unknown, Injected);
        }

        public void OnError(Exception error) { }
        public void OnCompleted() { }

        public void Dispose()
        {
            _all.Dispose();
            lock (_listeners)
                foreach (var listener in _listeners) listener.Dispose();
        }
    }

    private sealed record State(long DeadlineA, long DeadlineB, JobFinished? Applied = null);
    private sealed class ProbeActor : Contract.IActorType
    {
        internal int Entries { get; private set; }
        internal int Applications { get; private set; }
        internal string? Breaks { get; set; }
        public string Type => Kind;
        public bool Withholds(Contract.ActorHeader header) => false;
        public long TerminalGrowth(Contract.ActorHeader header, string state) => 0;
        public bool ProtectsDeletion(Contract.ActorHeader header, string state, long now) => false;
        public Contract.RestorePlan RestoreWaits(Contract.ActorHeader header, string state)
        {
            var saved = Json.Read<State>(state);
            return new([], [new Contract.JobSpec(A, null) { Deadline = saved.DeadlineA },
                new Contract.JobSpec(B, null) { Deadline = saved.DeadlineB }], []);
        }
        public ValueTask<object?> ExecuteJobAsync(Contract.IJob job, CancellationToken token)
        {
            Entries++;
            throw new InvalidOperationException("The local callback must not re-enter externally granted work.");
        }
        public ValueTask TurnAsync(Contract.IActorTurn turn, CancellationToken token)
        {
            foreach (var input in turn.Inbox)
            {
                if (input.Kind == Contract.Kinds.Start)
                {
                    turn.StartJob(A, timeout: TimeSpan.FromSeconds(55));
                    turn.StartJob(B, timeout: TimeSpan.FromSeconds(12));
                    turn.State = Json.Write(new State(turn.Now + 55_000, turn.Now + 12_000));
                }
                else if (input.Kind == "poison") throw new InvalidOperationException("Independent successful admission must Park this fixture.");
                else if (input is { Kind: Contract.Kinds.JobFinished, Payload: not null })
                {
                    var result = Json.Read<JobFinished>(input.Payload);
                    if (result.Key == Breaks) throw new InvalidOperationException("Applying this result fails.");
                    if (result.Key != B && Breaks is null) throw new InvalidOperationException("A must retain its live pair during B's recovery.");
                    Applications++;
                    turn.Record(JournalMarker);
                    turn.State = Json.Write(Json.Read<State>(turn.State) with { Applied = result });
                }
            }
            return ValueTask.CompletedTask;
        }
    }
}
