using Elsa.Workflows.Engine.Durable;
using Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;
using Elsa.Workflows.Engine.Actors;
using Elsa.Workflows.Engine.Persistence.Sqlite;
using Elsa.Actors.Nodes;
using Microsoft.Data.Sqlite;
using ActorCore = Elsa.Actors.Core;

namespace Elsa.Workflows.Engine.Model.Checks;

internal static partial class WorkerPickupRouteChecks
{
    private const string Kind = "pickup-route-fixture";

    internal static async Task<int> RunAsync(bool synchronous = false)
    {
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        var token = budget.Token;
        var folder = Directory.CreateTempSubdirectory(Kind);
        try
        {
            var path = await SqliteEmbeddedHosting.InstallShippedFileAsync(Path.Combine(folder.FullName, "pickup.db"),
                token,
                new RootPublicEventHost(Kind), ProductStore.MigrateSqliteAsync);
            var scope = Elsa.Actors.Testing.ContractScopes.Bind("default");
            var requests = SqliteEmbeddedHosting.CreateRequests(path, Kind, Kind, protectRootStart: Protect);
            var starts = requests.BindProtectedRootStarts(scope);
            var reads = SqliteEmbeddedHosting.CreateFoundationReads(path);
            var actor = new Probe();
            var refusal = new InvalidOperationException("The selected handler is temporarily unavailable.");
            var errors = new System.Collections.Concurrent.ConcurrentQueue<Exception>();
            var permitA = 0;
            var checksA = 0;
            var stopEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var stopObserved = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var discovered = new TaskCompletionSource<RoutedJob>(TaskCreationOptions.RunContinuationsAsynchronously);
            var stillQueued = new TaskCompletionSource<RoutedJob>(TaskCreationOptions.RunContinuationsAsynchronously);
            var resumeRoute = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var staleDenialRoute = new TaskCompletionSource<RoutedJob>(TaskCreationOptions.RunContinuationsAsynchronously);
            var resumeStaleDenialRoute = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var entries = new System.Collections.Concurrent.ConcurrentDictionary<string, ActorCore.IJob>();
            var givenBack = new System.Collections.Concurrent.ConcurrentDictionary<string, bool>();
            var cancellations = new System.Collections.Concurrent.ConcurrentDictionary<string, bool>();
            using var finishHeld = new ManualResetEventSlim();
            if (synchronous)
                actor.Callback = (job, stop) =>
                {
                    if (!entries.TryAdd(job.Key, job)) throw new InvalidOperationException("The same callback entered twice.");
                    try { finishHeld.Wait(stop); }
                    catch (OperationCanceledException) when (stop.IsCancellationRequested)
                    {
                        cancellations.TryAdd(job.Key, true);
                        throw;
                    }
                    return job.Key;
                };
            var pickup = RoutedJob.For(scope.Tenant, actor, RouteAsync, synchronous ? TimeSpan.FromSeconds(3) : null);
            await using var runtime = await SqliteEmbeddedHosting.StartFoundationAsync(path, Kind, actor,
                message => throw new InvalidOperationException(message),
                new LoopOptions { PollInterval = TimeSpan.FromMilliseconds(100) }, token, errors.Enqueue, requests,
                jobWorkers: pickup);

            if (synchronous)
            {
                await VerifySynchronousRenewalAsync();
                return 0;
            }

            var admitted = await starts.StartAsync("pair", Spec("pair"), token);
            Check(admitted is { Outcome: ActorCore.AdmissionOutcome.Accepted, Actor: not null }, "the pair uses protected admission");
            await actor.AppliedB.Task.WaitAsync(TimeSpan.FromSeconds(6), token);
            Check(errors.Contains(refusal) && !actor.AppliedA.Task.IsCompleted && actor.Entries == 1,
                "a throwing route leaves A queued while B enters and settles");
            await UntilAsync(() => Volatile.Read(ref checksA) >= 2);
            Check(!actor.AppliedA.Task.IsCompleted && actor.Entries == 1, "the route is reached again on a later pass without entering A");
            Volatile.Write(ref permitA, 1);
            await VerifyChangeWhileRoutingAsync(admitted.Actor!.Value, discovered.Task, resumeRoute, actor.AppliedA.Task, staleDenial: false);
            Check(actor.Entries == 2,
                "A settles on its first reserved attempt after the header changes without replaying B");

            var staleDenial = await StartAsync("stale-denial");
            await VerifyChangeWhileRoutingAsync(staleDenial, staleDenialRoute.Task, resumeStaleDenialRoute,
                actor.AppliedStaleDenial.Task, staleDenial: true);
            Check(actor.Entries == 3, "the stale denial does not consume the live callback's first assignment");

            var onStop = await starts.StartAsync("stop", Spec("stop"), token);
            Check(onStop is { Outcome: ActorCore.AdmissionOutcome.Accepted, Actor: not null }, "the stopping control starts through the same edge");
            await stopEntered.Task.WaitAsync(TimeSpan.FromSeconds(6), token);
            using var stopBudget = CancellationTokenSource.CreateLinkedTokenSource(token);
            stopBudget.CancelAfter(TimeSpan.FromSeconds(5));
            await runtime.StopAsync(stopBudget.Token);
            await stopObserved.Task.WaitAsync(stopBudget.Token);
            Check(stopObserved.Task.IsCompletedSuccessfully && actor.Entries == 3 && errors.All(error => ReferenceEquals(error, refusal)),
                "host stop cancels the pending route without entering its callback or reporting another route failure");
            return 0;

            async Task VerifyChangeWhileRoutingAsync(ActorCore.ActorRef target, Task<RoutedJob> discoveredRoute,
                TaskCompletionSource resume, Task applied, bool staleDenial)
            {
                var oldRoute = await discoveredRoute.WaitAsync(token);
                try
                {
                    var ingress = await SqliteEmbeddedHosting.OpenFoundationWithRequestsAsync(path, Kind, requests, token);
                    Check(oldRoute.Labels.All(label => label.Key != "binding") &&
                        await LeaseAsync(target, generation: 0) is { Number: 0, Slot: null, EnteredAt: null },
                        "the successful route is held after reading the original header and before reserving a slot");
                    Check((await ingress.SendAsync(scope, new ActorCore.Target.Ref(target), "change-binding", "change-binding",
                        cancellationToken: token)).Outcome == ActorCore.AdmissionOutcome.Accepted,
                        "an ordinary owner turn accepts the header change while the route is held");
                    ActorCore.ActorHeader? current;
                    while ((current = (await reads.GetAsync(scope, target, token))?.Header)?.Labels.GetValueOrDefault("binding") != "updated")
                        await Task.Delay(20, token);
                    Check(await LeaseAsync(target, generation: 0) is { Number: 0, Slot: null, EnteredAt: null } unchanged &&
                        unchanged.Deadline > await requests.ReadClockAsync(token),
                        "the updated header is committed with the original job still queued and its deadline live");
                    if (staleDenial)
                        Check(!actor.Withholds(current) && actor.Withholds(current with
                            { Labels = oldRoute.Labels.ToDictionary(StringComparer.Ordinal) }),
                            "the same authored predicate denies the routed header and permits the committed one");
                }
                finally { resume.TrySetResult(); }
                try { await applied.WaitAsync(TimeSpan.FromSeconds(6), token); }
                catch (TimeoutException)
                {
                    var stalled = await LeaseAsync(target, generation: 0);
                    Console.WriteLine($"After binding change (stale denial {staleDenial}): attempt {stalled.Number}, slot held {stalled.Slot is not null}, entered {stalled.EnteredAt is not null}, deadline live {stalled.Deadline > await requests.ReadClockAsync(token)}");
                    throw;
                }
                await UntilFinishedAsync(target);
                Check(await LeaseAsync(target, generation: 0) is { SettledAtFirstAttempt: true },
                    "the exact job settles on its original grant and releases its slot");
            }

            async ValueTask<bool> RouteAsync(RoutedJob dispatch, CancellationToken stop)
            {
                // The host that saves a job starts it with that save. Without a route it gives the job back, and from then on the job waits
                // for the pickup that these cases are about.
                if (dispatch.Key is "retired" or "queued" or "stale-denial" && givenBack.TryAdd(dispatch.Key, true)) return false;
                if (synchronous)
                {
                    if (dispatch.Key == "retired")
                    {
                        discovered.TrySetResult(dispatch);
                        await resumeRoute.Task.WaitAsync(stop);
                        return true;
                    }
                    if (dispatch.Key == "queued")
                    {
                        stillQueued.TrySetResult(dispatch);
                        return false;
                    }
                    return true;
                }
                if (dispatch.Key == "a")
                {
                    Interlocked.Increment(ref checksA);
                    if (Volatile.Read(ref permitA) == 0) throw refusal;
                    discovered.TrySetResult(dispatch);
                    await resumeRoute.Task.WaitAsync(stop);
                }
                if (dispatch.Key == "stale-denial")
                {
                    staleDenialRoute.TrySetResult(dispatch);
                    await resumeStaleDenialRoute.Task.WaitAsync(stop);
                }
                if (dispatch.Key != "stop") return true;
                stopEntered.TrySetResult();
                try { await Task.Delay(Timeout.InfiniteTimeSpan, stop); }
                catch (OperationCanceledException) when (stop.IsCancellationRequested)
                {
                    stopObserved.TrySetResult();
                    throw;
                }
                return false;
            }

            async Task VerifySynchronousRenewalAsync()
            {
                var ingress = await SqliteEmbeddedHosting.OpenFoundationWithRequestsAsync(path, Kind, requests, token);
                var held = await StartAsync("held");
                await UntilAsync(() => entries.ContainsKey("held"));
                var initial = await LeaseAsync(held, generation: 0);
                Check(initial is { Number: 1, Slot: not null, EnteredAt: not null, Until: not null },
                    "the synchronous callback starts after its exact entry commits");
                do { await Task.Delay(20, token); } while (await requests.ReadClockAsync(token) <= initial.Until);
                var renewed = await LeaseAsync(held, generation: 0);
                Check(renewed with { Until = initial.Until } == initial && renewed.Until > initial.Until &&
                    !cancellations.ContainsKey("held") && actor.Entries == 1,
                    $"the held synchronous callback keeps its entered attempt and deadline across the original horizon (attempt {renewed.Number})");
                finishHeld.Set();
                await UntilFinishedAsync(held);
                Check(actor.Entries == 1, "the renewed callback applies once");
                finishHeld.Reset();

                var retired = await StartAsync("retired");
                var previous = await discovered.Task.WaitAsync(token);
                Check(await LeaseAsync(retired, generation: 0) is { Number: 0, Slot: null, EnteredAt: null },
                    "the discovered ticket has no grant while its route is held");
                Check((await ingress.SendAsync(scope, new ActorCore.Target.Ref(retired), "cancel", "cancel",
                    cancellationToken: token)).Outcome == ActorCore.AdmissionOutcome.Accepted, "the owner receives retirement of the discovered ticket");
                await UntilFinishedAsync(retired);
                var queued = await StartAsync("queued");
                resumeRoute.TrySetResult();
                var current = await stillQueued.Task.WaitAsync(token);
                Check(actor.Entries == 1 && await LeaseAsync(retired, generation: 0) is { Slot: null, EnteredAt: null },
                    "retirement between discovery and acquisition refuses the old ticket and the sweep continues");
                Check(previous.TicketPayload != current.TicketPayload, "the two committed ticket bodies are distinct");
                var refused = await current.RefusesPayloadAsync(() => SqliteHostLifetimeChecks.OpenDb(path), previous.TicketPayload, token);
                Check(refused && await LeaseAsync(queued, generation: 0) is { Number: 0, Slot: null, EnteredAt: null } &&
                    actor.Entries == 1, "a body mismatch at the exact current identity leaves the ticket queued and ungranted");

                var cancelled = await StartAsync("cancel");
                await UntilAsync(() => entries.ContainsKey("cancel"));
                Check((await ingress.SendAsync(scope, new ActorCore.Target.Ref(cancelled), "cancel", "cancel",
                    cancellationToken: token)).Outcome == ActorCore.AdmissionOutcome.Accepted, "the owner receives the cancellation request");
                await UntilFinishedAsync(cancelled);
                await UntilAsync(() => cancellations.ContainsKey("cancel"));
                Check(actor.Entries == 2, "cancelling the exact job reaches the held callback without a replacement");

                var stopping = await StartAsync("stop");
                await UntilAsync(() => entries.ContainsKey("stop"));
                var stopLease = await LeaseAsync(stopping, generation: 0);
                using var stopBudget = CancellationTokenSource.CreateLinkedTokenSource(token);
                stopBudget.CancelAfter(TimeSpan.FromSeconds(5));
                await runtime.StopAsync(stopBudget.Token);
                await UntilAsync(() => cancellations.ContainsKey("stop"));
                Check(await requests.ReadClockAsync(token) < stopLease.Until &&
                    actor.Entries == 3 && errors.IsEmpty, "host stop cancels the synchronous callback before its lease expires");
            }

            async Task<ActorCore.ActorRef> StartAsync(string data)
            {
                var result = await starts.StartAsync(data, Spec(data), token);
                return result is { Outcome: ActorCore.AdmissionOutcome.Accepted, Actor: { } actorRef }
                    ? actorRef : throw new InvalidOperationException("The protected lifetime control did not start.");
            }

            async Task UntilFinishedAsync(ActorCore.ActorRef actorRef)
            {
                while ((await reads.GetAsync(scope, actorRef, token))?.Header.Status != ActorCore.ActorStatus.Finished)
                    await Task.Delay(20, token);
            }

            Task<LeaseSnapshot> LeaseAsync(ActorCore.ActorRef actorRef, long generation) =>
                ReadLeaseAsync(path, scope.Tenant, actorRef, generation, token);

            async Task UntilAsync(Func<bool> ready)
            {
                while (!ready()) await Task.Delay(20, token);
            }
        }
        finally { folder.Delete(recursive: true); }
    }

    private static async Task<LeaseSnapshot> ReadLeaseAsync(string path, string tenant, ActorCore.ActorRef actorRef,
        long generation, CancellationToken token, Func<Task>? holdRead = null)
    {
        await using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            { DataSource = path, Mode = SqliteOpenMode.ReadOnly }.ToString());
        await connection.OpenAsync(token);
        await using var query = connection.CreateCommand();
        query.CommandText = """
            SELECT a."AttemptNumber", a."Slot", a."EnteredAt", a."LeaseUntil", a."Deadline", a."Attempt"
            FROM "elsa_engine_worker_assignment" a JOIN "elsa_engine_root" b
              ON a."Tenant" = b."Tenant" AND a."Partition" = b."Partition" AND a."Actor" = b."Actor" AND a."Creation" = b."Creation"
            WHERE b."Tenant" = $tenant AND b."Reference" = $actor AND a."Generation" = $generation
            """;
        query.Parameters.AddWithValue("$tenant", tenant);
        query.Parameters.AddWithValue("$actor", actorRef.Id);
        query.Parameters.AddWithValue("$generation", generation);
        await using var rows = await query.ExecuteReaderAsync(token);
        if (holdRead is not null) await holdRead();
        return await rows.ReadAsync(token)
            ? new(rows.GetInt32(0), Optional(1), Optional(2), Optional(3), rows.GetInt64(4), rows.IsDBNull(5) ? null : rows.GetString(5))
            : new(-1, null, null, null, 0, null);

        long? Optional(int index) => rows.IsDBNull(index) ? null : rows.GetInt64(index);
    }

    private sealed record LeaseSnapshot(int Number, long? Slot, long? EnteredAt, long? Until, long Deadline, string? Attempt)
    {
        /// <summary>The first attempt ended the job. The row is gone when the turn took the result from memory, and keeps a receipt otherwise.</summary>
        public bool SettledAtFirstAttempt => this is { Number: 1 or < 0, Slot: null };
    }

    private static ActorCore.StartSpec Spec(string data) => new(Kind, data, Labels: new Dictionary<string, string> { ["executable"] = Kind });

    private static ValueTask<bool> Protect(PendingRootStart pending, CancellationToken token) =>
        ValueTask.FromResult(pending.Type == Kind && PendingRootStart.OwnsIssuance(pending.Issuance));

    private static void Check(bool success, string witness)
    {
        if (!success) throw new InvalidOperationException(witness);
        Console.WriteLine("ok " + witness);
    }

    private sealed class Probe : ActorCore.IActorType
    {
        private int _entries;
        private int _requireUpdatedHeader;
        private readonly HashSet<string> _refillApplied = [];
        internal int Entries => Volatile.Read(ref _entries);
        internal Func<ActorCore.IJob, CancellationToken, object?>? Callback { get; set; }
        internal TaskCompletionSource AppliedA { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource AppliedB { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource AppliedStaleDenial { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public string Type => Kind;
        public bool Withholds(ActorCore.ActorHeader header) => header.TypeData == "stale-denial" &&
            Volatile.Read(ref _requireUpdatedHeader) != 0 && header.Labels.GetValueOrDefault("binding") != "updated";
        public bool ProtectsDeletion(ActorCore.ActorHeader header, string state, long now) => false;
        public long TerminalGrowth(ActorCore.ActorHeader header, string state) => 0;
        public ActorCore.RestorePlan RestoreWaits(ActorCore.ActorHeader header, string state) => new([], [], []);

        public ValueTask<object?> ExecuteJobAsync(ActorCore.IJob job, CancellationToken token)
        {
            Interlocked.Increment(ref _entries);
            return ValueTask.FromResult(Callback is { } callback ? callback(job, token) : job.Key);
        }

        public ValueTask TurnAsync(ActorCore.IActorTurn turn, CancellationToken token)
        {
            foreach (var input in turn.Inbox)
                if (input.Kind == ActorCore.Kinds.Start)
                {
                    turn.State = "waiting";
                    if (turn.Header.TypeData == "refill")
                    {
                        foreach (var key in RefillKeys) turn.StartJob(key, timeout: TimeSpan.FromSeconds(20));
                    }
                    else if (turn.Header.TypeData == "pair")
                    {
                        turn.StartJob("a", timeout: TimeSpan.FromSeconds(20));
                        turn.StartJob("b", timeout: TimeSpan.FromSeconds(20));
                    }
                    else turn.StartJob(turn.Header.TypeData, "initial", TimeSpan.FromSeconds(turn.Header.TypeData == StuckJob ? 1 : 20));
                }
                else if (input.Kind == "change-binding")
                {
                    var labels = turn.Header.Labels.ToDictionary(StringComparer.Ordinal);
                    labels["binding"] = "updated";
                    if (turn.Header.TypeData == "stale-denial") Volatile.Write(ref _requireUpdatedHeader, 1);
                    turn.SetHeader(turn.Header.TypeData, labels);
                }
                else if (input.Kind == "cancel")
                {
                    turn.CancelJob(turn.Header.TypeData);
                    turn.End(ActorCore.ActorStatus.Finished);
                }
                else if (input is { Kind: ActorCore.Kinds.JobFinished, Payload: { } payload })
                {
                    var result = Elsa.Actors.Durable.Json.Read<ActorCore.JobFinished>(payload);
                    Check(result.Error is null, "the qualified callback reports success");
                    if (turn.Header.TypeData == "refill")
                    {
                        Check(RefillKeys.Contains(result.Key) && _refillApplied.Add(result.Key),
                            $"the refill run applies {result.Key} exactly once");
                        if (result.Key == "b") AppliedB.TrySetResult();
                        if (_refillApplied.Count == RefillKeys.Length) turn.End(ActorCore.ActorStatus.Finished);
                        continue;
                    }
                    if (result.Key == "a") AppliedA.TrySetResult();
                    else if (result.Key == "b") AppliedB.TrySetResult();
                    else if (result.Key == "stale-denial")
                    {
                        AppliedStaleDenial.TrySetResult();
                        turn.End(ActorCore.ActorStatus.Finished);
                    }
                    else if (result.Key is "held" or "next-read") turn.End(ActorCore.ActorStatus.Finished);
                    else throw new InvalidOperationException("An unexpected callback settled.");
                    if (turn.Header.TypeData == "pair" && AppliedA.Task.IsCompleted && AppliedB.Task.IsCompleted)
                        turn.End(ActorCore.ActorStatus.Finished);
                }
            return ValueTask.CompletedTask;
        }
    }
}
