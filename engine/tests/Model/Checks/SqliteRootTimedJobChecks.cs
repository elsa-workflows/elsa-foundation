using System.Collections.Concurrent;
using System.Text.Json;
using Elsa.Workflows.Engine.Hosting;
using Elsa.Workflows.Engine.TestSupport;
using Elsa.Workflows.Engine.Durable;
using Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;
using Elsa.Workflows.Engine.Persistence.Sqlite;
using Microsoft.EntityFrameworkCore;
using Contract = Elsa.Workflows.Engine.Contracts;
using Native = Elsa.Workflows.Engine.Model;
using NativeActor = Elsa.Workflows.Engine.Model.WorkflowActors.WorkflowActor;

namespace Elsa.Workflows.Engine.Model.Checks;

internal static partial class SqliteHostLifetimeChecks
{
    private const string TimedJobKind = "sqlite-timed-jobs";

    internal static async Task<int> RunTimedJobsAsync(bool fenceInBatch)
    {
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var token = budget.Token;
        var directory = Directory.CreateTempSubdirectory(TimedJobKind);
        try
        {
            await CheckNativeTimeLimitAsync(Path.Combine(directory.FullName, "native-time-limit.db"), fenceInBatch, token);
            var path = Path.Combine(directory.FullName, "timed.db");
            await InstallAsync(path, TimedJobKind, token);
            var scope = EmbeddedTenant.Bind(TimedJobKind);
            var ingress = await SqliteEmbeddedHosting.OpenFoundationAsync(path, TimedJobKind, cancellationToken: token);
            var actor = new TimedJobActor();
            var store = new EfStore(() => OpenDb(path), postgres: false, fenceInBatch);
            await using var db = OpenDb(path);

            await using var service = SqliteNode.Over(path, "sqlite-timed-node", actor,
                reason => throw new InvalidOperationException(reason), Loops, fenceInBatch).WithJobs(scope.Tenant, actor);
            await service.StartAsync(token);
            var chained = await StartAsync("chained");
            var issued = await WaitForAsync(chained, 1);
            var initialJob = await actor.FirstEntered.Task.WaitAsync(token);
            Require(issued is { Status: InstanceStatus.Running, NextJobGeneration: 1 } &&
                JobRegistry.Read(issued.Jobs) is [{ Generation: 0 }] &&
                initialJob is { AttemptNumber: 1, Deadline: > 0 } && initialJob.Actor == chained,
                "the first bind persists its running job generation and exposes the exact leased attempt");
            var stored = await db.Messages.AsNoTracking().Where(message => message.Target == issued.Actor.Id &&
                message.InboxScope == EfStore.RootTimedJobScope).OrderBy(message => message.Seq).ToListAsync(token);
            Require(stored.Count == 2 && stored[0].Kind == Kinds.JobDeadline && stored[0].Due == initialJob.Deadline &&
                stored[1].Kind == Kinds.Job && stored.All(message => message.JobGeneration == 0),
                "the checkpoint, ticket and absolute deadline commit together");

            actor.ReleaseFirst.TrySetResult();
            var chainedEnd = await WaitForAsync(chained, 3);
            Require(chainedEnd is { Status: InstanceStatus.Finished, TerminalRevision: 3, Jobs: null, NextJobGeneration: 2 } &&
                actor.ChainedApplied.SequenceEqual(["success", "failure"]),
                "a recorded result can issue the next timed generation and both outcomes are applied once");
            await RequireNoJobRowsAsync(chainedEnd);

            var timeout = await StartAsync("timeout");
            var expired = await WaitForAsync(timeout, 3);
            await actor.TimeoutCancelled.Task.WaitAsync(token);
            Require(expired is { Status: InstanceStatus.Finished, Jobs: null, NextJobGeneration: 1 } &&
                actor.TimeoutApplied == 1, "the database deadline wins and the actor applies one timeout");
            await RequireNoJobRowsAsync(expired);

            // Only a passed deadline settles a job as "timeout"; a handler that throws that text reports an ordinary failure.
            var reportedTimeout = await WaitForAsync(await StartAsync("reports-timeout"), 2);
            Require(reportedTimeout is { Status: InstanceStatus.Finished, TerminalRevision: 2 } && actor.ReportedError == "The background job failed: timeout",
                $"a handler that throws the text of a deadline settles as a failure (actual {reportedTimeout.Status}, {actor.ReportedError})");

            var terminalTimeout = await StartAsync("fault-on-timeout");
            var faulted = await WaitForAsync(terminalTimeout, 3);
            Require(faulted is { Status: InstanceStatus.Faulted, TerminalRevision: 3, TerminalAt: > 0, Jobs: null },
                "the model can end Faulted when applying a recorded timeout and commits an exact terminal mark");
            await RequireNoJobRowsAsync(faulted);

            var interrupted = await StartAsync("interrupted");
            await actor.InterruptedEntered.Task.WaitAsync(token);
            var stop = await ingress.SendAsync(scope, new Contract.Target.Ref(interrupted), "finish", "finish", cancellationToken: token);
            Require(stop.Outcome == Contract.AdmissionOutcome.Accepted, "an ordinary turn can finish with a job in flight");
            var finished = await WaitForAsync(interrupted, 2);
            await actor.InterruptedCancelled.Task.WaitAsync(token);
            Require(finished is { Status: InstanceStatus.Finished, TerminalRevision: 2, Jobs: null, NextJobGeneration: 1 },
                "the terminal checkpoint clears the active job atomically");
            await RequireNoJobRowsAsync(finished);

            await service.StopAsync(token);
            Require(service.LastError is null, "the timed job host stops cleanly");
            await CheckGatedJobShutdownAsync(Path.Combine(directory.FullName, "gated-clean.db"), scope, fenceInBatch, stopFirst: false, token);
            await CheckGatedJobShutdownAsync(Path.Combine(directory.FullName, "gated-stopped.db"), scope, fenceInBatch, stopFirst: true, token);
            return 0;

            async Task<Contract.ActorRef> StartAsync(string definition)
            {
                var result = await ingress.SendAsync(scope, new Contract.Target.Start(new(TimedJobKind, definition)),
                    definition, Contract.Kinds.Start, cancellationToken: token);
                Require(result is { Outcome: Contract.AdmissionOutcome.Accepted, Actor: not null }, "the timed job root is admitted");
                return result.Actor!.Value;
            }

            async Task<EfStore.RootImage> WaitForAsync(Contract.ActorRef reference, long revision)
            {
                while (true)
                {
                    token.ThrowIfCancellationRequested();
                    if (service.LastError is { } error) throw new InvalidOperationException("The timed job host failed.", error);
                    var image = await store.ReadFirstRootAsync(scope.Tenant, reference.Id, token);
                    if (image is not null && image.Revision >= revision) return image;
                    await Task.Delay(25, token);
                }
            }

            async Task RequireNoJobRowsAsync(EfStore.RootImage image) =>
                Require(!await db.Messages.AnyAsync(message => message.Target == image.Actor.Id &&
                    message.InboxScope == EfStore.RootTimedJobScope, token), "settlement leaves no physical ticket, deadline or result");
        }
        finally { directory.Delete(recursive: true); }
    }

    private static async Task CheckNativeTimeLimitAsync(string path, bool fenceInBatch, CancellationToken token)
    {
        await InstallAsync(path, NativeActor.ActorType, token);
        var scope = EmbeddedTenant.Bind(TimedJobKind);
        var ingress = await SqliteEmbeddedHosting.OpenFoundationAsync(path, NativeActor.ActorType, cancellationToken: token);
        var registry = new Elsa.Workflows.Engine.Model.WorkflowRegistry()
            .Add(Workflow("time-limit", Elsa.Workflows.Engine.Model.TestWf.Job<WaitsForItsLimit>("job", 2_000, "TimedOut")));
        var actor = new NativeActor([new Elsa.Workflows.Engine.Model.NativeExecutionModel(registry, new Elsa.Workflows.Engine.Model.NativeOptions())]);
        var store = new EfStore(() => OpenDb(path), postgres: false, fenceInBatch);
        await using var service = SqliteNode.Over(path, "native-time-limit", actor,
            reason => throw new InvalidOperationException(reason), Loops, fenceInBatch).WithJobs(scope.Tenant, actor);
        await service.StartAsync(token);

        var limited = await RunAsync("time-limit");
        var journal = await store.ReadJournalOfAsync(0, limited.Actor.Id, 0, token);
        var reachedTimeout = journal.Sum(row => JsonSerializer.Deserialize<JsonElement[]>(row.Entries)!
            .Count(entry => entry.ValueKind == JsonValueKind.String && entry.GetString() == "finish:elapsed:TimedOut"));
        Require(limited is { Status: InstanceStatus.Finished, TerminalRevision: 2, Jobs: null } &&
            reachedTimeout == 1, $"a passed time limit takes the declared TimedOut branch exactly once (actual {limited.Status} at {limited.TerminalRevision})");
        await service.StopAsync(token);
        Require(service.LastError is null, "the time limit check leaves a clean owner");

        async Task<EfStore.RootImage> RunAsync(string definition)
        {
            var start = NativeActor.Start(Elsa.Workflows.Engine.Model.NativeExecutionModel.Start(definition));
            var committed = await ingress.SendAsync(scope, new Contract.Target.Start(start), definition,
                Contract.Kinds.Start, cancellationToken: token);
            Require(committed is { Outcome: Contract.AdmissionOutcome.Accepted, Actor: not null }, "the timed Native test workflow is admitted");
            while (true)
            {
                if (service.LastError is { } error) throw new InvalidOperationException("The timed Native test owner failed.", error);
                var image = await store.ReadFirstRootAsync(scope.Tenant, committed.Actor!.Value.Id, token);
                if (image is { TerminalRevision: not null }) return image;
                await Task.Delay(20, token);
            }
        }

        static Elsa.Workflows.Engine.Model.Workflow Workflow(string definition, Elsa.Workflows.Engine.Model.Node job) =>
            Elsa.Workflows.Engine.Model.Wf.Workflow(definition, Elsa.Workflows.Engine.Model.TestWf.Flowchart("flow",
                [job, Elsa.Workflows.Engine.Model.Wf.Finish("elapsed", "TimedOut")], [new Elsa.Workflows.Engine.Model.Connection("job", "elapsed", "TimedOut")]));
    }

    public sealed class WaitsForItsLimit : Elsa.Workflows.Engine.Model.Activity<string>
    {
        protected override async ValueTask<Elsa.Workflows.Engine.Model.Transition> ExecuteAsync(Elsa.Workflows.Engine.Model.TestContext context)
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, context.CancellationToken);
            return Complete("unexpected");
        }
    }

    private sealed class TimedJobActor : Contract.IActorType
    {
        internal TaskCompletionSource<Contract.IJob> FirstEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource ReleaseFirst { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource TimeoutCancelled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource InterruptedEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource InterruptedCancelled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal ConcurrentQueue<string> ChainedApplied { get; } = new();
        internal int TimeoutApplied { get; private set; }
        internal string? ReportedError { get; private set; }

        public string Type => TimedJobKind;
        public bool Withholds(Contract.ActorHeader header) => false;
        public bool ProtectsDeletion(Contract.ActorHeader header, string state, long now) => false;
        public long TerminalGrowth(Contract.ActorHeader header, string state) => 0;
        public Contract.RestorePlan RestoreWaits(Contract.ActorHeader header, string state) => throw new NotSupportedException();

        public ValueTask TurnAsync(Contract.IActorTurn turn, CancellationToken token)
        {
            if (turn.StartSettings is not null)
            {
                var key = turn.Header.TypeData;
                var seconds = key switch { "timeout" or "fault-on-timeout" => 4, _ => 20 };
                turn.StartJob(key, timeout: TimeSpan.FromSeconds(seconds));
                turn.State = "\"waiting\"";
                return ValueTask.CompletedTask;
            }
            if (turn.Inbox is [{ Kind: "finish" }] && turn.Header.TypeData == "interrupted")
                turn.End(Contract.ActorStatus.Finished);
            else
            {
                if (turn.Inbox is not [{ Kind: Contract.Kinds.JobFinished, Payload: { } payload }])
                    throw new InvalidOperationException("The actor expected one recorded job result.");
                var result = Json.Read<Contract.JobFinished>(payload);
                switch (result)
                {
                    case { Key: "chained", Error: null, Result: "\"success\"" }:
                        ChainedApplied.Enqueue("success");
                        turn.StartJob("failure", timeout: TimeSpan.FromSeconds(20));
                        turn.Record(new { Step = "second" });
                        break;
                    case { Key: "failure", Error: "test failure" }:
                        ChainedApplied.Enqueue("failure");
                        turn.End(Contract.ActorStatus.Finished);
                        break;
                    case { Key: "timeout", Error: "timeout" }:
                        TimeoutApplied++;
                        turn.End(Contract.ActorStatus.Finished);
                        break;
                    case { Key: "reports-timeout", Error: { } reported }:
                        ReportedError = reported;
                        turn.End(Contract.ActorStatus.Finished);
                        break;
                    case { Key: "fault-on-timeout", Error: "timeout" }:
                        turn.End(Contract.ActorStatus.Faulted);
                        break;
                    default:
                        throw new InvalidOperationException("The recorded result did not match the active job.");
                }
            }
            return ValueTask.CompletedTask;
        }

        public async ValueTask<object?> ExecuteJobAsync(Contract.IJob job, CancellationToken token)
        {
            switch (job.Key)
            {
                case "chained":
                    FirstEntered.TrySetResult(job);
                    await ReleaseFirst.Task.WaitAsync(token);
                    return "success";
                case "failure":
                    throw new InvalidOperationException("test failure");
                case "reports-timeout":
                    throw new InvalidOperationException("timeout");
                case "timeout":
                case "fault-on-timeout":
                    return await WaitForCancellationAsync(TimeoutCancelled, token);
                case "interrupted":
                    InterruptedEntered.TrySetResult();
                    return await WaitForCancellationAsync(InterruptedCancelled, token);
                default:
                    throw new InvalidOperationException("The timed job attempt is unexpected.");
            }
        }

        private static async Task<object?> WaitForCancellationAsync(TaskCompletionSource cancelled, CancellationToken token)
        {
            try { await Task.Delay(Timeout.InfiniteTimeSpan, token); }
            finally { if (token.IsCancellationRequested) cancelled.TrySetResult(); }
            return null;
        }
    }
}
