using System.Collections.Concurrent;
using System.Reflection;
using Kernel.Durable;
using Kernel.EntityFramework;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Contract = Kernel.Foundation.Contracts;

namespace Kernel.Native.Run;

/// <summary>Exercises the generated-root timed ticket, settlement, and reload paths on the relational providers.</summary>
internal static class RootTimedJobOverlapChecks
{
    private const string Tenant = "timed-overlap";
    private const string First = "A";
    private const string Second = "B";
    private const string Refill = "C";
    private const string AdmitSecond = "admit-b";
    private static readonly TimeSpan Lease = TimeSpan.FromMinutes(1);

    internal static async Task<int> RunAsync(bool postgres, bool fenceInBatch, bool overlap)
    {
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(75));
        var token = budget.Token;
        var directory = postgres ? null : Directory.CreateTempSubdirectory("root-timed-overlap-");
        try
        {
            var options = new DbContextOptionsBuilder<KernelDb>();
            if (postgres)
                options.UseNpgsql(Environment.GetEnvironmentVariable("KERNEL_PREVIEW_POSTGRES")
                    ?? throw new InvalidOperationException("Use an empty PostgreSQL qualification database."));
            else
                options.UseSqlite(new SqliteConnectionStringBuilder
                {
                    DataSource = Path.Combine(directory!.FullName, "overlap.db"), ForeignKeys = true
                }.ConnectionString);

            var definitions = new SqliteAdmissionDefinitions();
            KernelDb Open() => postgres ? KernelDb.ForPostgresRootSelfTimedQualification(options.Options)
                : KernelDb.ForSqliteRootSelfTimedQualification(options.Options, definitions);
            EfStore NewStore() => new(Open, postgres, fenceInBatch) { CommitSql = CommitSql.Owned };
            var store = NewStore();
            var postgresAdmission = new PostgresRootAdmission(Open, TimeSpan.Zero);
            var sqliteAdmission = new SqliteRootAdmission(Open, TimeSpan.Zero, definitions);
            await using (var db = Open())
            {
                if (postgres)
                {
                    Check(await PostgresFixtureDatabase.IsEmptyAsync(db, token), "the PostgreSQL database starts empty");
                    await store.CreateAsync(1);
                    await postgresAdmission.InstallAsync(token);
                }
                else
                    await EfStore.InstallSqliteShippedAsync(db, 1, token);

                Console.WriteLine($"provider={db.Database.ProviderName} profile={db.RequiredFormat} in-batch={fenceInBatch} overlap={overlap}");
            }

            var spec = new StartSpec(Probe.ActorType, "root");
            var reference = postgres
                ? (await postgresAdmission.AdmitAsync(Tenant, "root", spec, cancellationToken: token)).Reference
                : (await sqliteAdmission.StartAsync(Tenant, "root", spec, null, null, token)).Actor!.Value.Id;
            var firstActor = new Probe(overlap);
            CommitBatch? secondSettlement = null;
            Exception? secondAdmissionFailure = null;
            var transport = DispatchProxy.Create<IKernelStore, PostgresRootParkOpeningChecks.ObservedCommit>();
            var observed = (PostgresRootParkOpeningChecks.ObservedCommit)(object)transport;
            observed.Store = store;
            observed.Write = async (batch, ct) =>
            {
                var secondStart = batch.Turns.SingleOrDefault(turn =>
                    turn.Sent.Any(message => message.Kind == Kinds.Job && message.Read<JobTicket>().Key == Second));
                if (secondStart is not null)
                    Console.WriteLine($"B reached the provider commit at revision {secondStart.Row?.Revision} " +
                        $"with pending keys [{string.Join(",", JobRegistry.Read(secondStart.Row?.Jobs).Select(job => job.Key))}].");
                try
                {
                    var committed = await store.CommitAsync(batch, ct);
                    if (committed.Landed && batch.Turns.Any(turn =>
                            turn.FoundationRootJobCompletion?.Original.Read<JobTicket>().Key == Second))
                        secondSettlement = batch;
                    return committed;
                }
                catch (Exception error) when (secondStart is not null)
                {
                    secondAdmissionFailure = error;
                    throw;
                }
            };

            PendingJob firstJob;
            PendingJob refillJob;
            CreationAddress restoredRoot;
            long settledRevision;
            await using (var worker = await TakeAsync(store, transport, "original", firstActor))
            {
                await DriveAsync(worker, () => Task.FromResult(firstActor.Attempts.ContainsKey(First)));
                var initial = await ReadAsync(store, reference);
                firstJob = RequireJobs(initial, First).Single();
                Check(initial.Image.Revision == 1 && firstJob.Generation == 0 &&
                    firstActor.Attempts[First].Job.Deadline == firstJob.Deadline,
                    "A's actual callback uses its committed generation-zero ticket and deadline");
                WriteSnapshot("before-b", initial);

                if (!overlap)
                {
                    await CompleteAsync(worker, initial, firstActor, First);
                    await DriveAsync(worker, async () => (await ReadAsync(store, reference)).Image.Status == InstanceStatus.Finished);
                    RequireFinished(await ReadAsync(store, reference), First);
                    return 0;
                }

                Check(postgres
                    ? await postgresAdmission.AdmitDirectAsync(Tenant, reference, AdmitSecond, AdmitSecond, cancellationToken: token) == true
                    : (await sqliteAdmission.SendAsync(Tenant, new(reference), AdmitSecond, AdmitSecond, null, null, null, token))
                        .Outcome == Contract.AdmissionOutcome.Accepted,
                    "B's command is admitted to the same root while A is gated");
                try
                {
                    await DriveAsync(worker, () => Task.FromResult(firstActor.Attempts.ContainsKey(Second)));
                }
                catch
                {
                    WriteSnapshot("after-failed-b", await ReadAsync(store, reference));
                    if (secondAdmissionFailure is { } refusal)
                        throw new InvalidOperationException("The generated root must durably admit B while A remains pending.", refusal);
                    throw;
                }
                var both = await ReadAsync(store, reference);
                var jobs = RequireJobs(both, First, Second);
                Check(jobs[0] == firstJob && firstActor.Attempts[Second].Job.Deadline == jobs[1].Deadline,
                    "B enters with its own deadline while A has the original ticket and deadline");
                await CompleteAsync(worker, both, firstActor, Second);
                await DriveAsync(worker, () => Task.FromResult(firstActor.Attempts.ContainsKey(Refill)));
                var refilled = await ReadAsync(store, reference);
                var outstanding = RequireJobs(refilled, First, Refill);
                refillJob = outstanding[1];
                restoredRoot = refilled.Image.Actor;
                settledRevision = refilled.Image.Revision;
                Check(outstanding[0] == firstJob && Results(refilled).SequenceEqual([Second]) &&
                    firstActor.Attempts[Refill].Job.Deadline == refillJob.Deadline && secondSettlement is not null,
                    "B settles first and its result turn fills the freed slot with C");
                WriteSnapshot("refilled-before-reopen", refilled);
            }

            var reopened = NewStore();
            var nextActor = new Probe(overlap);
            await using var successor = await TakeAsync(reopened, reopened, "successor", nextActor);
            await DriveAsync(successor, () => Task.FromResult(nextActor.Attempts.ContainsKey(First) &&
                nextActor.Attempts.ContainsKey(Refill)));
            var restored = await ReadAsync(reopened, reference);
            Check(restored.Image.Actor == restoredRoot &&
                RequireJobs(restored, First, Refill).SequenceEqual([firstJob, refillJob]) &&
                restored.Image.Revision == settledRevision && Results(restored).SequenceEqual([Second]) &&
                nextActor.Attempts[First].Job.Deadline == firstJob.Deadline &&
                nextActor.Attempts[Refill].Job.Deadline == refillJob.Deadline &&
                !nextActor.Attempts.ContainsKey(Second),
                "reopen recovers both original tickets and deadlines without repeating B");
            WriteSnapshot("reopened", restored);

            // Replay the authentic B batch at the current fence and position, so the former owner's stale fence
            // cannot be the reason it is refused. Keep the consumed ticket and completion proof exactly as recorded.
            var fence = successor.Fences.Single();
            var replay = secondSettlement! with { Epoch = fence.Epoch, Position = fence.Position };
            try
            {
                var duplicate = await reopened.CommitAsync(replay, token);
                Console.WriteLine($"B replay returned landed={duplicate.Landed}; verify the persisted result and tickets.");
            }
            catch (NotSupportedException error) when (error.Message == "The PostgreSQL root owner cannot persist this batch without dropping effects.")
            {
                Console.WriteLine("ok the provider refused B's stale settlement envelope");
            }
            var afterReplay = await ReadAsync(reopened, reference);
            Check(afterReplay.Image.Revision == settledRevision && RequireJobs(afterReplay, First, Refill).SequenceEqual([firstJob, refillJob]) &&
                Results(afterReplay).SequenceEqual([Second]), "B's replay leaves both survivor tickets and the applied result unchanged");
            await CompleteAsync(successor, afterReplay, nextActor, Refill);
            await DriveAsync(successor, async () => Results(await ReadAsync(reopened, reference)).Length == 2);
            var beforeLast = await ReadAsync(reopened, reference);
            Check(RequireJobs(beforeLast, First).Single() == firstJob, "settling C leaves A outstanding");
            await CompleteAsync(successor, beforeLast, nextActor, First);
            await DriveAsync(successor, async () => (await ReadAsync(reopened, reference)).Image.Status == InstanceStatus.Finished);
            RequireFinished(await ReadAsync(reopened, reference), Second, Refill, First);
            return 0;

            async Task<Worker> TakeAsync(EfStore backing, IKernelStore writer, string node, Probe actor)
            {
                await backing.EnableRootSelfSendsAsync(token);
                await backing.EnableRootJobsAsync(token);
                var scope = postgres ? backing.BindWorkerNode(actor.Withholds) : backing.BindSqliteWorkerNode(actor.Withholds);
                var adapter = new ActorAdapter(new EfStore.RootHeaders(scope), actor, backing.RootSelfIssuer,
                    rootJobHandle: backing.RootJobHandle, rootTimedJobClock: backing.ReadRootTimedJobPublicationTimeAsync);
                var worker = new Worker(node, 0, writer, adapter, new WorkerOptions { Lease = Lease, PassTurnBudget = 1 });
                if (await new DurableHost([worker]).ActivateAsync(0, token) == worker) return worker;
                await worker.DisposeAsync();
                throw new InvalidOperationException("The qualification worker must own the partition.");
            }

            async Task<Snapshot> ReadAsync(EfStore backing, string rootReference)
            {
                var image = await backing.ReadFirstRootAsync(Tenant, rootReference, token)
                    ?? throw new InvalidOperationException("The root has no committed checkpoint.");
                await using var db = Open();
                var inbox = await db.Messages.AsNoTracking().Where(message => message.Target == image.Actor.Id && !message.Done)
                    .OrderBy(message => message.Seq).ToArrayAsync(token);
                return new(image, inbox);
            }

            async Task DriveAsync(Worker worker, Func<Task<bool>> reached)
            {
                while (!await reached())
                {
                    await worker.WokenAsync(null, token);
                    await worker.RunAsync(token);
                    if (!worker.Owns) throw new InvalidOperationException("The qualification worker lost its fence.");
                    if (!await reached()) await Task.Delay(20, token);
                }
            }

            async Task CompleteAsync(Worker worker, Snapshot snapshot, Probe actor, string key)
            {
                var driver = worker.JobCompletion(snapshot.Image.Actor.Id, key, 1)
                    ?? throw new InvalidOperationException($"Job {key} has no running driver.");
                actor.Attempts[key].Release.SetResult();
                await driver.WaitAsync(token);
            }
        }
        finally { directory?.Delete(recursive: true); }
    }

    private static PendingJob[] RequireJobs(Snapshot snapshot, params string[] keys)
    {
        var registered = JobRegistry.Read(snapshot.Image.Jobs).OrderBy(job => job.Generation).ToArray();
        var rows = snapshot.Inbox.Where(row => row.InboxScope == EfStore.RootTimedJobScope).ToArray();
        Check(snapshot.Image.Status == InstanceStatus.Running && registered.Select(job => job.Key).SequenceEqual(keys) &&
            rows.Length == keys.Length * 2, $"root has exactly the live jobs [{string.Join(",", keys)}]");
        return registered.Select(job =>
        {
            var ticket = rows.Single(row => row.Kind == Kinds.Job && row.JobGeneration == job.Generation);
            var timer = rows.Single(row => row.Kind == Kinds.JobDeadline && row.JobGeneration == job.Generation);
            var payload = Json.Read<JobTicket>(ticket.Payload!);
            Check(payload.Key == job.Key && payload.Deadline == timer.Due && timer.Due > 0,
                $"job {job.Key} retains its registered generation and paired deadline");
            return new PendingJob(job.Key, job.Generation, ticket.Id, ticket.Seq, timer.Id, timer.Due);
        }).ToArray();
    }

    private static string[] Results(Snapshot snapshot) => Json.Read<string[]>(snapshot.Image.State!);

    private static void RequireFinished(Snapshot final, params string[] results)
    {
        Check(final.Image is { Status: InstanceStatus.Finished, Jobs: null } &&
            final.Inbox.All(row => row.InboxScope != EfStore.RootTimedJobScope) &&
            Results(final).SequenceEqual(results), "terminal root retains exactly the ordered results and no live timed rows");
        WriteSnapshot("terminal", final);
    }

    private static void WriteSnapshot(string phase, Snapshot snapshot) =>
        Console.WriteLine($"{phase}: revision={snapshot.Image.Revision} status={snapshot.Image.Status} " +
            $"next-generation={snapshot.Image.NextJobGeneration} jobs={snapshot.Image.Jobs ?? "none"} " +
            $"inbox=[{string.Join("; ", snapshot.Inbox.Select(row => $"{row.Kind}:{row.JobGeneration}:{row.Id}:due={row.Due}"))}]");

    private sealed record Snapshot(EfStore.RootImage Image, MessageEntity[] Inbox);
    private sealed record PendingJob(string Key, long Generation, string Ticket, long Sequence, string Timer, long Deadline);
    private sealed record Attempt(Contract.IJob Job)
    {
        internal TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private sealed class Probe(bool overlap) : Contract.IActorType
    {
        internal const string ActorType = "root-timed-overlap";
        internal ConcurrentDictionary<string, Attempt> Attempts { get; } = new(StringComparer.Ordinal);
        public string Type => ActorType;
        public bool Withholds(Contract.ActorHeader header) => false;
        public Contract.RestorePlan RestoreWaits(Contract.ActorHeader header, string state) => new([], [], []);
        public long TerminalGrowth(Contract.ActorHeader header, string state) => 0;
        public bool ProtectsDeletion(Contract.ActorHeader header, string state, long now) => false;

        public async ValueTask<object?> ExecuteJobAsync(Contract.IJob job, CancellationToken cancellationToken)
        {
            var attempt = new Attempt(job);
            Check(Attempts.TryAdd(job.Key, attempt), $"physical callback for {job.Key} enters once per owner");
            await attempt.Release.Task.WaitAsync(cancellationToken);
            return job.Key;
        }

        public ValueTask TurnAsync(Contract.IActorTurn turn, CancellationToken cancellationToken)
        {
            var results = turn.State is { } stored ? Json.Read<string[]>(stored) : [];
            foreach (var input in turn.Inbox)
            {
                if (input.Kind == Contract.Kinds.Start)
                    turn.StartJob(First, timeout: TimeSpan.FromSeconds(50));
                else if (input.Kind == AdmitSecond)
                    turn.StartJob(Second, timeout: TimeSpan.FromSeconds(55));
                else if (input.Kind == Contract.Kinds.JobFinished)
                {
                    var outcome = Json.Read<Contract.JobFinished>(input.Payload!);
                    Check(outcome.Error is null && outcome.Result == Json.Write(outcome.Key) && !results.Contains(outcome.Key),
                        $"the actor applies the exact successful result for {outcome.Key} once");
                    results = [.. results, outcome.Key];
                    if (outcome.Key == Second) turn.StartJob(Refill, timeout: TimeSpan.FromSeconds(60));
                }
            }
            turn.State = Json.Write(results);
            if (results.Length == (overlap ? 3 : 1)) turn.End(Contract.ActorStatus.Finished);
            return ValueTask.CompletedTask;
        }
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
        Console.WriteLine("ok " + message);
    }
}
