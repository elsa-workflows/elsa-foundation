using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using Elsa.Workflows.Engine.TestSupport;
using Elsa.Workflows.Engine.Actors;
using Elsa.Workflows.Engine.Persistence.Sqlite;
using Elsa.Workflows.Engine.Nodes;
using ActorCore = Elsa.Actors.Core;
using Contract = Elsa.Workflows.Engine.Contracts;

namespace Elsa.Workflows.Engine.Model.Checks;

internal static class SqliteLocalJobWakeChecks
{
    private const string Kind = "local-job-wake";

    internal static async Task<int> RunAsync()
    {
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(35));
        var token = budget.Token;
        var folder = Directory.CreateTempSubdirectory(Kind);
        try
        {
            var path = Path.Combine(folder.FullName, "wakes.db");
            var scope = ContractScopes.Bind("default");
            var foundation = SqliteEmbeddedFoundation.WithRootStartProtection(path, Kind, Kind, Protect, RootAdmissionPressure.DefaultTenantRequestsPerSecond);
            await foundation.InstallAsync(token);
            var requests = SqliteEmbeddedHosting.CreateRequests(path, Kind, Kind, protectRootStart: Protect);
            var starts = requests.BindProtectedRootStarts(scope);
            var reads = foundation.CreateReads();
            var actor = new Probe();
            await using var runtime = await SqliteEmbeddedHosting.StartFoundationAsync(path, Kind, actor,
                message => throw new InvalidOperationException(message),
                new LoopOptions { PollInterval = TimeSpan.FromSeconds(8) }, token, requests: requests, jobWorkers: CheckJobWorkers.For(scope.Tenant, actor),
                auxiliaryActor: new Elsa.Workflows.Engine.Model.WorkflowActors.ScheduleActor());
            try
            {
                var due = Field<long[]>(runtime, "_due");
                var clock = Field<Stopwatch>(runtime, "_clock");
                var scheduler = Field<TaskScheduler>(runtime, "_scheduler");
                bool Idle() => Volatile.Read(ref due[0]) is var next && next != long.MaxValue && next > clock.ElapsedMilliseconds;
                await UntilAsync(() => runtime.Runtime.Owns(0) && Idle());

                Contract.Admission accepted = null!;
                await HoldSchedulerAsync(async () =>
                {
                    accepted = await starts.StartAsync("protected", new(Kind, "job"), token);
                    Check(accepted is { Outcome: Contract.AdmissionOutcome.Accepted, Actor: not null } &&
                        Volatile.Read(ref due[0]) == 0 && !actor.JobEntered.Task.IsCompleted,
                        "protected admission commits and schedules its owner before any turn can enter");
                });
                await actor.JobEntered.Task.WaitAsync(TimeSpan.FromSeconds(4), token);
                await UntilAsync(Idle);
                await HoldSchedulerAsync(async () =>
                {
                    actor.FinishJob.TrySetResult();
                    using var publication = CancellationTokenSource.CreateLinkedTokenSource(token);
                    publication.CancelAfter(TimeSpan.FromSeconds(3));
                    while (Volatile.Read(ref due[0]) != 0)
                        await Task.Delay(10, publication.Token);
                    Check(!actor.Applied.Task.IsCompleted, "ordinary job publication schedules a pass while the owner is held");
                });
                Check(await actor.Applied.Task.WaitAsync(TimeSpan.FromSeconds(4), token) is { Key: "work", Result: "7", Error: null },
                    "the awakened owner applies the original worker value");
                await WaitFinishedAsync(accepted.Actor!.Value);

                // Drop only the hint. Send the same protected start through the real edge, then force a scheduler pass.
                await UntilAsync(Idle);
                Contract.Admission unsignaled = null!;
                await HoldSchedulerAsync(async () =>
                {
                    Check(await starts.StartAsync("protected", new(Kind, "job"), token) is
                        { Outcome: Contract.AdmissionOutcome.Duplicate, Actor: { } duplicate } && duplicate == accepted.Actor &&
                        Volatile.Read(ref due[0]) > 0, "an exact duplicate returns its receipt without scheduling another pass");
                    requests.DetachStartWake(runtime);
                    try { unsignaled = await starts.StartAsync("poll", new(Kind, "poll"), token); }
                    finally { requests.AttachStartWake(runtime); }
                    Check(unsignaled is { Outcome: Contract.AdmissionOutcome.Accepted, Actor: not null } &&
                        Volatile.Read(ref due[0]) > 0, "the fallback control commits a creator without a hint");
                    typeof(RuntimeNode).GetMethod("WakeQualifiedWorkerResult", BindingFlags.Instance | BindingFlags.NonPublic)!
                        .Invoke(runtime, [0]);
                });
                await UntilAsync(Idle);
                Check(!actor.Polled.Task.IsCompleted, "a scheduler-only pass did not read the new creator");
                await actor.Polled.Task.WaitAsync(token);
                await WaitFinishedAsync(unsignaled.Actor!.Value);
                Check(actor.Entries == 1 && runtime.Errors == 0, "periodic polling recovers the missing inbox hint");
                await runtime.StopAsync(token);
                Check(Field<RuntimeNode?>(requests, "startWake") is null, "stopping detaches the protected-start hint");

                async Task HoldSchedulerAsync(Func<Task> work)
                {
                    using var release = new ManualResetEventSlim();
                    var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    var blocker = Task.Factory.StartNew(() =>
                    {
                        held.TrySetResult();
                        release.Wait(token);
                    }, token, TaskCreationOptions.DenyChildAttach, scheduler);
                    try
                    {
                        await held.Task.WaitAsync(token);
                        Check(Idle(), "the fixture holds an idle scope");
                        await work();
                    }
                    finally
                    {
                        release.Set();
                        await blocker;
                    }
                }

                async Task WaitFinishedAsync(ActorCore.ActorRef reference)
                {
                    while ((await reads.GetAsync(scope, reference, token))?.Header.Status != ActorCore.ActorStatus.Finished)
                        await Task.Delay(10, token);
                }
            }
            finally { actor.FinishJob.TrySetResult(); }
            return 0;

            async Task UntilAsync(Func<bool> ready)
            {
                while (!ready()) await Task.Delay(10, token);
            }
        }
        finally { folder.Delete(recursive: true); }
    }

    private static ValueTask<bool> Protect(PendingRootStart pending, CancellationToken token) =>
        ValueTask.FromResult(pending.Type == Kind && PendingRootStart.OwnsIssuance(pending.Issuance));

    private static T Field<T>(object instance, string name) =>
        (T)instance.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(instance)!;

    private static void Check(bool success, string witness)
    {
        if (!success) throw new InvalidOperationException(witness);
        Console.WriteLine("ok " + witness);
    }

    private sealed class Probe : ActorCore.IActorType
    {
        internal TaskCompletionSource JobEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource FinishJob { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource<ActorCore.JobFinished> Applied { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Polled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal int Entries { get; private set; }
        public string Type => Kind;
        public bool Withholds(ActorCore.ActorHeader header) => false;
        public bool ProtectsDeletion(ActorCore.ActorHeader header, string state, long now) => false;
        public long TerminalGrowth(ActorCore.ActorHeader header, string state) => 0;
        public ActorCore.RestorePlan RestoreWaits(ActorCore.ActorHeader header, string state) => new([], [], []);

        public async ValueTask<object?> ExecuteJobAsync(ActorCore.IJob job, CancellationToken token)
        {
            Entries++;
            JobEntered.TrySetResult();
            await FinishJob.Task.WaitAsync(token);
            return 7;
        }

        public ValueTask TurnAsync(ActorCore.IActorTurn turn, CancellationToken token)
        {
            foreach (var input in turn.Inbox)
                if (input.Kind == ActorCore.Kinds.Start && turn.Header.TypeData == "job")
                {
                    turn.State = "waiting";
                    turn.StartJob("work", timeout: TimeSpan.FromSeconds(25));
                }
                else if (input.Kind == ActorCore.Kinds.Start)
                {
                    Polled.TrySetResult();
                    turn.End(ActorCore.ActorStatus.Finished);
                }
                else if (input.Kind == ActorCore.Kinds.JobFinished)
                {
                    Applied.TrySetResult(JsonSerializer.Deserialize<ActorCore.JobFinished>(input.Payload!, JsonSerializerOptions.Web)!);
                    turn.End(ActorCore.ActorStatus.Finished);
                }
            return ValueTask.CompletedTask;
        }
    }
}
