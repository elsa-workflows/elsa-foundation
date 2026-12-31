using Elsa.Workflows.Engine.Actors;
using Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;
using Elsa.Workflows.Engine.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using ActorCore = Elsa.Actors.Core;

namespace Elsa.Workflows.Engine.Model.Checks;

/// <summary>A workflow that failed at its start or on the result of a job goes on after a Retry, exactly once, also when its host is lost in between.</summary>
internal static class RootParkRetryChecks
{
    internal static async Task<int> RunAsync(bool server)
    {
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = budget.Token;
        var directory = server ? null : Directory.CreateTempSubdirectory("root-park-retry-");
        try
        {
            var options = new DbContextOptionsBuilder<EngineDb>();
            if (server) options.UseServer(ServerDatabase.Connection);
            else options.UseSqlite(new SqliteConnectionStringBuilder { DataSource = Path.Combine(directory!.FullName, "park.db") }.ConnectionString);
            var events = new RootPublicEventHost(Probe.ActorType);
            EngineDb Open() => new(options.Options, events);
            var store = new ComposedStore(Open) { SharesWorkerJobOrigin = (_, data) => data == Probe.Carrier };
            await using var db = Open();
            await ProductStore.PrepareAsync(db, token);
            await store.PrepareOwnerAsync(token);

            const string tenant = "park-retry";
            // Larger than what a recovery delivers at once.
            var input = "with null\0 and unmatched \ud800" + new string('x', ParkedOperatorCommands.RecoveryBytes);
            var probe = new Probe();
            var adapter = store.Adapter(store.BindWorkerNode(), probe, heldReplies: false, contributions: false);
            var admission = new RootAdmission(Open, TimeSpan.FromMinutes(1));

            var early = await StartAsync("early");
            Check(await admission.AdmitDirectAsync(tenant, early.Id, "before-first-turn", "note", null, cancellationToken: token) == true,
                "a message arrives before the first turn");
            StoreProbe.RootSnapshot parked;
            await using (var owner = await OwnAsync("first"))
            {
                parked = await DriveAsync(owner, early, row => row is { Status: InstanceStatus.Faulted, Revision: 2 });
                Check(!await CanRecoverAsync(early, ActorCore.RecoverMode.Resume), "a workflow that failed at its start offers no Resume");
                await RecoverAsync(early, "resume", retry: false);
                parked = await DriveAsync(owner, early, row => row.Revision > 2);
                Check(parked is { Status: InstanceStatus.Faulted, State: null } && probe.Starts.Count == 1 &&
                      (await store.ReadJournalOfAsync(0, parked.Actor.Id, 0, token)).Any(entry => entry.Entries.Contains("\"Reason\":\"plan\"", StringComparison.Ordinal)),
                    "a workflow without state can't resume without its start");

                await RecoverAsync(early, "still-failing", retry: true);
                await DriveAsync(owner, early, row => row.Status == InstanceStatus.Faulted && probe.Starts.Count == 2);
                await RecoverAsync(early, "retry", retry: true);
                probe.Repaired = true;
                await DriveAsync(owner, early, row => row.Status == InstanceStatus.Running, stopBeforeNextTurn: true);
                Check(probe.Starts.Count == 2, "the host is lost after it saved the Retry and before it delivered the start");
            }

            ActorCore.ActorRef ended;
            await using (var owner = await OwnAsync("second"))
            {
                await FinishAsync(owner);
                probe.Repaired = false;
                ended = await StartAsync("ended");
                await DriveAsync(owner, ended, row => row.Status == InstanceStatus.Faulted);
                await RecoverAsync(ended, "retry-ended", retry: true);
                await DriveAsync(owner, ended, row => row.Status == InstanceStatus.Running, stopBeforeNextTurn: true);
            }
            probe.Repaired = true;
            await using var last = await OwnAsync("third");
            var running = ParkedOperatorSelections.SealRunning(await admission.OpenJournalCursorAsync(token), tenant, ended.Id);
            Check((await admission.OperateAsync(tenant, ended, "end", Kinds.Terminate, running, null, null, token)).Outcome == ActorCore.AdmissionOutcome.Accepted,
                "an operator ends a workflow between its Retry and the delivery of the start");
            await CheckNothingIsKeptAsync(await DriveAsync(last, ended, row => row.Status == InstanceStatus.Cancelled));

            await CheckTooManyArrivalsAsync(last);
            await CheckSharedOriginAsync(last);
            return 0;

            async Task FinishAsync(OwnerDriver successor)
            {
                // In one go: the job starts with the turn that takes the start, and would run again if its host stopped in between.
                await DriveAsync(successor, early, row => row.Status == InstanceStatus.Faulted && probe.Results.Count == 1);
                Check(probe.Starts.SequenceEqual([input, input, input]) && probe.Notes == 1,
                    "the next host delivers the same start once, before the message that arrived after it");

                await RecoverAsync(early, "retry-result", retry: true);
                var finished = await DriveAsync(successor, early, row => row.Status == InstanceStatus.Finished);
                Check(probe.Results is ["\"done\"", "\"done\""] && probe.Jobs == 1 && probe.Starts.Count == 3 && finished.Jobs is null,
                    "a workflow that failed on the result of its job gets that result again, and the job does not run again");
                await CheckNothingIsKeptAsync(finished);
            }

            async Task CheckTooManyArrivalsAsync(OwnerDriver owner)
            {
                probe.Results.Clear();
                var crowded = await StartAsync("crowded");
                var failed = await DriveAsync(owner, crowded, row => row.Status == InstanceStatus.Faulted);
                Check(await CanRecoverAsync(crowded, ActorCore.RecoverMode.Retry) && await CanRecoverAsync(crowded, ActorCore.RecoverMode.Resume),
                    "a workflow that has a state offers a Retry and a Resume");
                for (var index = 0; index <= ParkedOperatorCommands.PageRows; index++)
                    await admission.AdmitDirectAsync(tenant, crowded.Id, "arrival-" + index, "note", null, cancellationToken: token);
                await DriveAsync(owner, crowded, _ => db.Messages.Count(row => row.Target == failed.Actor.Id && row.InboxScope == InboxKey.OccurrenceScope && row.Done) > ParkedOperatorCommands.PageRows);
                Check(!await CanRecoverAsync(crowded, ActorCore.RecoverMode.Retry) && !await CanRecoverAsync(crowded, ActorCore.RecoverMode.Resume),
                    "it offers neither once more has arrived than one recovery can deliver");
            }

            // Detached background work counts as work of the workflow that started it.
            async Task CheckSharedOriginAsync(OwnerDriver owner)
            {
                probe.Repaired = false;
                var starter = await DriveAsync(owner, await StartAsync("starter", Probe.Starter), row => row.Status == InstanceStatus.Finished);
                var carrier = probe.Started!.Value;
                await DriveAsync(owner, carrier, row => row.Status == InstanceStatus.Faulted);
                await RecoverAsync(carrier, "retry-carrier", retry: true);
                probe.Repaired = true;
                var started = await DriveAsync(owner, carrier, row => row.Jobs is not null);
                Check(await db.Database.SqlQuery<string>($"""
                    SELECT "OriginActor" AS "Value" FROM "elsa_engine_worker_assignment" WHERE "Actor" = {started.Actor.Id}
                    """).SingleAsync(token) == starter.Actor.Id, "the job of a retried start still belongs to the workflow that started it");
            }

            async Task CheckNothingIsKeptAsync(StoreProbe.RootSnapshot ended) =>
                Check(!await db.Messages.AnyAsync(row => row.Target == ended.Actor.Id && row.InboxScope != InboxKey.OccurrenceScope, token),
                    "nothing that the workflow kept is left");

            async Task<ActorCore.ActorRef> StartAsync(string operation, string definition = "{}") =>
                new((await admission.AdmitAsync(tenant, operation, new StartSpec(Probe.ActorType, definition, input), cancellationToken: token)).Reference);

            async Task RecoverAsync(ActorCore.ActorRef target, string operation, bool retry)
            {
                var mark = await ReadMarkAsync(target);
                var selection = ParkedOperatorSelections.SealPark(await admission.OpenJournalCursorAsync(token), tenant, target.Id, mark.Revision, mark.At);
                Check(await CanRecoverAsync(target, ActorCore.RecoverMode.Retry) &&
                      (await admission.OperateAsync(tenant, target, operation, ActorCore.Kinds.Recover, selection, null, null, token, retryFailedDelivery: retry))
                          .Outcome == ActorCore.AdmissionOutcome.Accepted, $"the workflow offers a Retry, and {operation} is accepted");
            }

            async Task<bool> CanRecoverAsync(ActorCore.ActorRef target, ActorCore.RecoverMode mode) =>
                await store.Snapshot.CanRecoverAsync(tenant, target.Id, await ReadMarkAsync(target), mode, token);

            async Task<ParkStamp> ReadMarkAsync(ActorCore.ActorRef target) =>
                await store.Snapshot.ReadActorAsync(tenant, target.Id, token) is ({ ParkRevision: { } revision, ParkAt: { } at }, _)
                    ? new(revision, at) : throw new InvalidOperationException("The workflow isn't parked.");

            async Task<OwnerDriver> OwnAsync(string name)
            {
                var worker = new OwnerDriver(name, 0, store.WorkerStore, adapter, new DriverOptions { Lease = TimeSpan.FromSeconds(30), PassTurnBudget = 1, MaxAttempts = 3 });
                Check(await new OwnerHost([worker]).ActivateAsync(0, token) == worker, $"the {name} host takes the partition");
                return worker;
            }

            async Task<StoreProbe.RootSnapshot> DriveAsync(OwnerDriver owner, ActorCore.ActorRef target, Func<StoreProbe.RootSnapshot, bool> ready, bool stopBeforeNextTurn = false)
            {
                probe.HoldsStart = stopBeforeNextTurn;
                await using var jobs = owner.StartJobs(store, adapter, tenant, probe);
                while (true)
                {
                    if (await store.ReadFirstRootAsync(tenant, target.Id, token) is { } row && ready(row)) return row;
                    await owner.WokenAsync(null, token);
                    await owner.RunAsync(token);
                    await Task.Delay(10, token);
                }
            }
        }
        finally { directory?.Delete(recursive: true); }
    }

    private static void Check(bool passed, string description)
    {
        if (!passed) throw new InvalidOperationException(description);
        Console.WriteLine("ok " + description);
    }

    private sealed class Probe : ActorCore.IActorType
    {
        internal const string ActorType = "park-retry";
        internal const string Starter = "starter";
        internal const string Carrier = "carrier";
        private int _jobs;
        internal bool Repaired { get; set; }
        internal bool HoldsStart { get; set; }
        internal List<string?> Starts { get; } = [];
        internal List<string?> Results { get; } = [];
        internal ActorCore.ActorRef? Started { get; private set; }
        internal int Notes { get; private set; }
        internal int Jobs => _jobs;
        public string Type => ActorType;
        public bool Withholds(ActorCore.ActorHeader header) => false;
        public long TerminalGrowth(ActorCore.ActorHeader header, string state) => 0;
        public bool ProtectsDeletion(ActorCore.ActorHeader header, string state, long now) => false;
        public ActorCore.RestorePlan RestoreWaits(ActorCore.ActorHeader header, string state) => new([], [new("work", null)], []);

        public ValueTask<object?> ExecuteJobAsync(ActorCore.IJob job, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _jobs);
            return ValueTask.FromResult<object?>("done");
        }

        public async ValueTask TurnAsync(ActorCore.IActorTurn turn, CancellationToken cancellationToken)
        {
            foreach (var message in turn.Inbox)
                switch (message.Kind)
                {
                    case ActorCore.Kinds.Start when turn.Header.TypeData == Starter:
                        Started = turn.Start(new(ActorType, Carrier), detached: true);
                        turn.End(ActorCore.ActorStatus.Finished);
                        break;
                    case ActorCore.Kinds.Start:
                        if (HoldsStart) await Task.Delay(Timeout.Infinite, cancellationToken);
                        Starts.Add(message.Payload);
                        if (!Repaired) throw new InvalidOperationException("the start failed");
                        turn.StartJob("work", timeout: TimeSpan.FromSeconds(30));
                        turn.State = "\"started\"";
                        break;
                    case ActorCore.Kinds.Terminate:
                        turn.End(ActorCore.ActorStatus.Cancelled);
                        break;
                    case "note":
                        if (turn.State is null) throw new InvalidOperationException("the message came before the start");
                        Notes++;
                        break;
                    case ActorCore.Kinds.JobFinished:
                        Results.Add(Json.Read<JobFinished>(message.Payload!).Result);
                        if (Results.Count == 1) throw new InvalidOperationException("the result failed");
                        turn.End(ActorCore.ActorStatus.Finished);
                        break;
                }
        }
    }
}
