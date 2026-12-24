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

    internal static async Task<int> RunAsync(bool postgres, bool fenceInBatch, string scenario)
    {
        var shipped = scenario is "shipped-single" or "shipped-overlap";
        var overlap = scenario is "overlap" or "same-turn" or "shipped-overlap" or "timeout" or "terminal";
        var sameTurn = scenario == "same-turn";
        var timeout = scenario == "timeout";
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
            KernelDb Profile(bool shipped) => (postgres, shipped) switch
            {
                (true, true) => KernelDb.ForPostgresRootShipped(options.Options, new(Probe.ActorType, false)),
                (true, false) => KernelDb.ForPostgresRootMultiTimedJobQualification(options.Options),
                (false, true) => KernelDb.ForSqliteRootRuntime(options.Options, definitions, publicEventHost: new(Probe.ActorType, false)),
                (false, false) => KernelDb.ForSqliteRootMultiTimedJobQualification(options.Options, definitions)
            };
            KernelDb Open() => Profile(shipped);
            KernelDb OpenIncompatible() => Profile(!shipped);
            EfStore NewStore() => new(Open, postgres, fenceInBatch) { CommitSql = CommitSql.Owned };
            var store = NewStore();
            var postgresAdmission = new PostgresRootAdmission(Open, TimeSpan.Zero);
            var sqliteAdmission = new SqliteRootAdmission(Open, TimeSpan.Zero, definitions);
            await using (var db = Open())
            {
                if (postgres)
                {
                    Check(await PostgresFixtureDatabase.IsEmptyAsync(db, token), "the PostgreSQL database starts empty");
                    await ProductStore.PrepareAsync(Open, token);
                }
                else
                    await ProductStore.InstallSqliteAsync(db, 1, token);

                Console.WriteLine($"provider={db.Database.ProviderName} profile={db.RequiredFormat} in-batch={fenceInBatch} case={scenario}");
            }

            await RequireIncompatibleRefusalAsync("fresh");
            var spec = new StartSpec(Probe.ActorType, "root");
            var reference = postgres
                ? (await postgresAdmission.AdmitAsync(Tenant, "root", spec, cancellationToken: token)).Reference
                : (await sqliteAdmission.StartAsync(Tenant, "root", spec, null, null, token)).Actor!.Value.Id;
            var firstActor = new Probe(overlap, sameTurn, timeout, scenario);
            IReadOnlyList<Message>? firstStart = null;
            CommitBatch? secondSettlement = null;
            Exception? secondAdmissionFailure = null;
            var transport = DispatchProxy.Create<IKernelStore, PostgresRootParkOpeningChecks.ObservedCommit>();
            var observed = (PostgresRootParkOpeningChecks.ObservedCommit)(object)transport;
            observed.Store = store;
            observed.Write = async (batch, ct) =>
            {
                firstStart ??= batch.Turns.FirstOrDefault(turn =>
                    turn.Expected is null && turn.Sent.Any(message => message.Kind == Kinds.Job))?.Sent;
                var secondStart = batch.Turns.SingleOrDefault(turn =>
                    turn.Sent.Any(message => message.Kind == Kinds.Job && message.Read<JobTicket>().Key == Second));
                if (secondStart is not null)
                    Console.WriteLine($"B reached the provider commit at revision {secondStart.Row?.Revision} " +
                        $"with pending keys [{string.Join(",", JobRegistry.Read(secondStart.Row?.Jobs).Select(job => job.Key))}].");
                if (scenario == "overlap" && secondStart is { Sent: [var deadline, var ticket] })
                {
                    var old = firstStart ?? throw new InvalidOperationException("The first committed ticket must be captured.");
                    await RejectAsync([deadline with { Due = deadline.Due + 1 }, ticket], "mismatched deadline");
                    await RejectAsync([deadline, ticket, deadline, ticket], "duplicate ticket");
                    await RejectAsync([.. old, deadline, ticket], "reused committed generation");
                    var row = secondStart.Row!;
                    foreach (var counter in new long?[] { row.NextJobGeneration - 1, 0, null })
                        await RejectAsync([deadline, ticket], $"job counter {counter?.ToString() ?? "none"} after {row.NextJobGeneration}",
                            row with { NextJobGeneration = counter });

                    async Task RejectAsync(Message[] sends, string label, InstanceRow? row = null)
                    {
                        var changed = batch with { Turns = [.. batch.Turns.Select(turn =>
                            turn == secondStart ? turn with { Sent = sends, Row = row ?? turn.Row } : turn)] };
                        try
                        {
                            Check(!(await store.CommitAsync(changed, ct)).Landed, $"the writer refuses {label}");
                        }
                        catch (NotSupportedException error) when (error.Message == "The PostgreSQL root owner cannot persist this batch without dropping effects.")
                        {
                            Console.WriteLine($"ok the writer refuses {label}");
                        }
                    }
                }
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
                firstJob = RequireJobs(initial, sameTurn ? [First, Second] : [First])[0];
                var expectedGeneration = scenario == "drop-first" ? 1 : 0;
                var expectedCursor = sameTurn || scenario == "drop-first" ? 2 : 1;
                Check(initial.Image.Revision == 1 && firstJob.Generation == expectedGeneration &&
                    initial.Image.NextJobGeneration == expectedCursor && firstActor.Attempts[First].Job.Deadline == firstJob.Deadline &&
                    !firstActor.Attempts.ContainsKey("withdrawn"),
                    "A enters with the committed generation and deadline, and a withdrawn job never enters");
                WriteSnapshot("initial", initial);

                if (!overlap)
                {
                    await CompleteAsync(worker, initial, firstActor, First);
                    await DriveAsync(worker, async () => (await ReadAsync(store, reference)).Image.Status == InstanceStatus.Finished);
                    RequireFinished(await ReadAsync(store, reference), First);
                    await RequireIncompatibleRefusalAsync("reopened");
                    return 0;
                }

                if (!sameTurn)
                {
                    Check(postgres
                        ? await postgresAdmission.AdmitDirectAsync(Tenant, reference, AdmitSecond, AdmitSecond, cancellationToken: token) == true
                        : (await sqliteAdmission.SendAsync(Tenant, new(reference), AdmitSecond, AdmitSecond, null, null, null, token))
                            .Outcome == Contract.AdmissionOutcome.Accepted,
                        "B's command is admitted to the same root while A is gated");
                }
                try
                {
                    await DriveAsync(worker, () => Task.FromResult(firstActor.Attempts.ContainsKey(Second)));
                }
                catch
                {
                    var refused = await ReadAsync(store, reference);
                    WriteSnapshot("after-failed-b", refused);
                    if (secondAdmissionFailure is { } refusal)
                    {
                        if (shipped)
                        {
                            Check(refused.Image.Revision == 1 && RequireJobs(refused, First).Single() == firstJob &&
                                refused.Inbox.Any(message => message.Kind == AdmitSecond) && !firstActor.Attempts.ContainsKey(Second),
                                "the shipped store refuses B before its callback or checkpoint and preserves A");
                            return 0;
                        }
                        throw new InvalidOperationException("The generated root must durably admit B while A remains pending.", refusal);
                    }
                    throw;
                }
                var both = await ReadAsync(store, reference);
                var jobs = RequireJobs(both, First, Second);
                Check(jobs[0] == firstJob && firstActor.Attempts[Second].Job.Deadline == jobs[1].Deadline,
                    "B enters with its own deadline while A has the original ticket and deadline");
                if (scenario == "terminal")
                {
                    await CompleteAsync(worker, both, firstActor, Second);
                    await DriveAsync(worker, async () => (await ReadAsync(store, reference)).Image.Status == InstanceStatus.Finished);
                    RequireFinished(await ReadAsync(store, reference), Second);
                    Check(firstActor.Attempts[First].Cancellation.IsCancellationRequested && !firstActor.Attempts.ContainsKey(Refill),
                        "the early model end cancels the surviving driver without starting C");
                    return 0;
                }

                var lateDriver = timeout ? worker.JobCompletion(both.Image.Actor.Id, Second, 1)
                    ?? throw new InvalidOperationException("The timeout control requires an entered B driver.") : null;
                try
                {
                    if (!timeout) await CompleteAsync(worker, both, firstActor, Second);
                    await DriveAsync(worker, () => Task.FromResult(firstActor.Attempts.ContainsKey(Refill)));
                    var refilled = await ReadAsync(store, reference);
                    var outstanding = RequireJobs(refilled, First, Refill);
                    refillJob = outstanding[1];
                    restoredRoot = refilled.Image.Actor;
                    settledRevision = refilled.Image.Revision;
                    Check(outstanding[0] == firstJob && Results(refilled).SequenceEqual([Second]) &&
                        firstActor.Attempts[Refill].Job.Deadline == refillJob.Deadline && (timeout || secondSettlement is not null),
                        "B settles first and its result turn fills the freed slot with C");
                    WriteSnapshot("refilled-before-reopen", refilled);

                    if (lateDriver is not null)
                    {
                        var late = firstActor.Attempts[Second];
                        Check(late.Cancellation.IsCancellationRequested && !lateDriver.IsCompleted,
                            "B timed out independently while its entered callback still held a result");
                        late.Release.SetResult();
                        await lateDriver.WaitAsync(token);
                        await worker.WokenAsync(null, token);
                        await worker.RunAsync(token);
                        var afterLate = await ReadAsync(store, reference);
                        Check(afterLate.Image.Revision == settledRevision && Results(afterLate).SequenceEqual([Second]) &&
                            RequireJobs(afterLate, First, Refill).SequenceEqual([firstJob, refillJob]),
                            "B's actual late result changes neither the checkpoint nor either surviving ticket");
                    }

                    // Exercise an older lone generation separately from the multi-ticket cold load.
                    if (sameTurn)
                    {
                        await CompleteAsync(worker, refilled, firstActor, Refill);
                        await DriveAsync(worker, async () => Results(await ReadAsync(store, reference)).Length == 2);
                        var beforeReopen = await ReadAsync(store, reference);
                        Check(RequireJobs(beforeReopen, First).Single() == firstJob, "settling C leaves A outstanding");
                        settledRevision = beforeReopen.Image.Revision;
                    }
                }
                finally
                {
                    if (lateDriver is not null) firstActor.Attempts[Second].Release.TrySetResult();
                }
            }

            await RequireIncompatibleRefusalAsync("reopened");
            var reopened = NewStore();
            var nextActor = new Probe(overlap, sameTurn, timeout, scenario);
            await using var successor = await TakeAsync(reopened, reopened, "successor", nextActor);
            await DriveAsync(successor, () => Task.FromResult(nextActor.Attempts.ContainsKey(First)));
            var restored = await ReadAsync(reopened, reference);
            var remainingKeys = sameTurn ? new[] { First } : [First, Refill];
            var remainingJobs = sameTurn ? new[] { firstJob } : [firstJob, refillJob];
            var applied = sameTurn ? new[] { Second, Refill } : [Second];
            Check(restored.Image.Actor == restoredRoot &&
                RequireJobs(restored, remainingKeys).SequenceEqual(remainingJobs) &&
                restored.Image.Revision == settledRevision && Results(restored).SequenceEqual(applied) &&
                nextActor.Attempts[First].Job.Deadline == firstJob.Deadline &&
                !nextActor.Attempts.ContainsKey(Second),
                "reopen retains the original tickets and deadlines without repeating B");
            WriteSnapshot("reopened", restored);

            // Replay the authentic B batch at the current fence and position.
            if (secondSettlement is { } completed)
            {
                var fence = successor.Fences.Single();
                var replay = completed with { Epoch = fence.Epoch, Position = fence.Position };
                try
                {
                    var duplicate = await reopened.CommitAsync(replay, token);
                    Check(!duplicate.Landed, "the provider refuses B's replay at the current fence and position");
                }
                catch (NotSupportedException error) when (error.Message == "The PostgreSQL root owner cannot persist this batch without dropping effects.")
                {
                    Console.WriteLine("ok the provider refused B's stale settlement envelope");
                }
            }
            var afterReplay = await ReadAsync(reopened, reference);
            Check(afterReplay.Image.Revision == settledRevision && RequireJobs(afterReplay, remainingKeys).SequenceEqual(remainingJobs) &&
                Results(afterReplay).SequenceEqual(applied), "B's replay preserves the checkpoint and every surviving ticket");

            // The existing recovery gate may run interrupted drivers serially after ownership changes.
            await CompleteAsync(successor, afterReplay, nextActor, First);
            if (!sameTurn)
            {
                await DriveAsync(successor, () => Task.FromResult(nextActor.Attempts.ContainsKey(Refill)));
                var beforeRefill = await ReadAsync(reopened, reference);
                Check(RequireJobs(beforeRefill, Refill).Single() == refillJob &&
                    nextActor.Attempts[Refill].Job.Deadline == refillJob.Deadline,
                    "C runs with its original ticket and deadline after the interrupted A settles");
                await CompleteAsync(successor, beforeRefill, nextActor, Refill);
            }
            await DriveAsync(successor, async () => (await ReadAsync(reopened, reference)).Image.Status == InstanceStatus.Finished);
            RequireFinished(await ReadAsync(reopened, reference), sameTurn ? [Second, Refill, First] : [Second, First, Refill]);
            return 0;

            async Task RequireIncompatibleRefusalAsync(string phase)
            {
                var incorrect = new EfStore(OpenIncompatible, postgres, fenceInBatch) { CommitSql = CommitSql.Owned };
                await using var db = Open();
                var before = await CountsAsync();
                await RefusesAsync(async () => { await incorrect.ReadFirstRootAsync(Tenant, "root", token); });
                await RefusesAsync(async () => { await incorrect.NodeHeartbeatAsync("wrong-format", Lease, Lease, token); });
                var wrongActor = new Probe(overlap, sameTurn, timeout, scenario);
                await RefusesAsync(async () =>
                {
                    await using var wrong = await TakeAsync(incorrect, incorrect, "wrong-format", wrongActor);
                    await wrong.RunAsync(token);
                });
                Check(await CountsAsync() == before && wrongActor.Attempts.IsEmpty,
                    $"the incompatible reader and writer refuse the {phase} store without writes or callbacks");

                async Task<(int Instances, int Nodes, int Messages)> CountsAsync() =>
                    (await db.Instances.CountAsync(token), await db.Nodes.CountAsync(token), await db.Messages.CountAsync(token));

                async Task RefusesAsync(Func<Task> operation)
                {
                    try { await operation(); }
                    catch (StoreFormatException error) when (error.Message.StartsWith("Unsupported kernel store versions.", StringComparison.Ordinal))
                    {
                        Console.WriteLine($"{phase} {error.Message}");
                        return;
                    }
                    throw new InvalidOperationException("The incompatible client must refuse before reading or writing actor work.");
                }
            }

            async Task<Worker> TakeAsync(EfStore backing, IKernelStore writer, string node, Probe actor)
            {
                await backing.EnableRootSelfSendsAsync(token);
                await backing.EnableRootJobsAsync(token);
                if (shipped) await backing.EnableRootChildrenAsync(token);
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
    private sealed record Attempt(Contract.IJob Job, CancellationToken Cancellation)
    {
        internal TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private sealed class Probe(bool overlap, bool sameTurn, bool timeout, string scenario) : Contract.IActorType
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
            var attempt = new Attempt(job, cancellationToken);
            Check(Attempts.TryAdd(job.Key, attempt), $"physical callback for {job.Key} enters once per owner");
            if (timeout && job.Key == Second)
                await attempt.Release.Task;
            else
                await attempt.Release.Task.WaitAsync(cancellationToken);
            return job.Key;
        }

        public ValueTask TurnAsync(Contract.IActorTurn turn, CancellationToken cancellationToken)
        {
            var results = turn.State is { } stored ? Json.Read<string[]>(stored) : [];
            foreach (var input in turn.Inbox)
            {
                if (input.Kind == Contract.Kinds.Start)
                {
                    if (scenario == "drop-first") turn.StartJob("withdrawn", timeout: TimeSpan.FromSeconds(45));
                    turn.StartJob(First, timeout: TimeSpan.FromSeconds(50));
                    if (scenario == "drop-tail") turn.StartJob("withdrawn", timeout: TimeSpan.FromSeconds(45));
                    if (scenario is "drop-first" or "drop-tail") turn.CancelJob("withdrawn");
                    if (sameTurn) StartSecond();
                }
                else if (input.Kind == AdmitSecond)
                    StartSecond();
                else if (input.Kind == Contract.Kinds.JobFinished)
                {
                    var outcome = Json.Read<Contract.JobFinished>(input.Payload!);
                    var valid = timeout && outcome.Key == Second
                        ? outcome.Error == "timeout" && outcome.Result is null
                        : outcome.Error is null && outcome.Result == Json.Write(outcome.Key);
                    Check(valid && !results.Contains(outcome.Key), $"the actor applies the exact result for {outcome.Key} once");
                    results = [.. results, outcome.Key];
                    if (outcome.Key == Second && scenario != "terminal")
                        turn.StartJob(Refill, timeout: TimeSpan.FromSeconds(60));
                }
            }
            turn.State = Json.Write(results);
            if (results.Length == (overlap && scenario != "terminal" ? 3 : 1)) turn.End(Contract.ActorStatus.Finished);
            return ValueTask.CompletedTask;

            void StartSecond() => turn.StartJob(Second, timeout: TimeSpan.FromSeconds(timeout ? 3 : 55));
        }
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
        Console.WriteLine("ok " + message);
    }
}
