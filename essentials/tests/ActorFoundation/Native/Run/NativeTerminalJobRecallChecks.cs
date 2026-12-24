using System.Collections.Concurrent;
using System.Text.Json;
using Kernel.Durable;
using Kernel.EntityFramework;
using Microsoft.EntityFrameworkCore;
using Contract = Kernel.Foundation.Contracts;
using WorkflowRuntime = Kernel.WorkflowActor.WorkflowRuntime;

namespace Kernel.Native.Run;

/// <summary>An ordinary native end may recall a sibling timer while settling a live timed job.</summary>
internal static class NativeTerminalJobRecallChecks
{
    private const string FaultCode = "expected.partner";
    private static readonly ConcurrentDictionary<string, int> JobEntries = new(StringComparer.Ordinal);
    private static readonly Shape[] Shapes =
    [
        new("finish-threshold", Timer: true, Job: true),
        new("finish-explicit", Timer: true, Job: true, End.ExplicitFinish),
        new("finish-timer-only", Timer: true, Job: false),
        new("finish-job-only", Timer: false, Job: true),
        new("fault-timer-only", Timer: true, Job: false, End.Fault),
        new("fault-job-only", Timer: false, Job: true, End.Fault),
        new("fault-job-and-timer", Timer: true, Job: true, End.Fault)
    ];

    private enum End { Threshold, ExplicitFinish, Fault }
    private sealed record Shape(string Name, bool Timer, bool Job, End Outcome = End.Threshold);
    internal sealed record Ended(Contract.ActorRef Actor, string Case, string Event, long Revision, bool Faulted);
    private sealed record Checkpoint(long Revision, long? TerminalRevision, int Pending, int Protected, int Waits);

    internal static void AddTo(WorkflowRegistry registry)
    {
        foreach (var shape in Shapes)
        {
            var winner = Wf.Node<Event>("receive", ("EventName", shape.Name), ("CanStartWorkflow", false));
            var branches = new List<Node>();
            if (shape.Timer) branches.Add(TestWf.Delay("timer", 600_000));
            if (shape.Job) branches.Add(TestWf.AsBackground(new Node("job", typeof(HeldJob)) { JobTimeout = TimeSpan.FromMinutes(5) }));
            branches.Add(shape.Outcome switch
            {
                End.Threshold => winner,
                End.ExplicitFinish => TestWf.Sequence("winner", winner, Wf.Finish("finish", "Done")),
                End.Fault => TestWf.Sequence("winner", winner,
                    TestWf.Fault("fault", Binding.Literal(FaultCode), Binding.Literal("Expected fault beside a timed wait"))),
                _ => throw new InvalidOperationException("Unknown terminal path.")
            });
            registry.Add(Wf.Workflow(shape.Name, TestWf.Parallel("parallel", shape.Outcome == End.Threshold ? 1 : null, branches.ToArray())));
        }
    }

    internal static async Task<Ended[]> VerifyFirstOwnerAsync(Func<KernelDb> open, Contract.BoundScope scope,
        Contract.IIngress ingress, Contract.IActorReads reads, CancellationToken token)
    {
        var runtime = new WorkflowRuntime(ingress, reads);
        var endedRuns = new List<Ended>();
        foreach (var mode in new[] { Modes.Balanced, Modes.Durable })
        foreach (var shape in Shapes)
        {
            var name = shape.Name + "-" + mode;
            var prior = JobEntries.Count;
            var admitted = await runtime.StartAsync(scope, name, NativeExecutionModel.Start(shape.Name, mode), cancellationToken: token);
            if (admitted is not { Outcome: Contract.AdmissionOutcome.Accepted, Actor: { } actor })
                throw new InvalidOperationException($"{name} start was refused ({admitted.Outcome}).");

            var pending = (shape.Timer ? 1 : 0) + (shape.Job ? 2 : 0);
            Checkpoint first;
            do
            {
                first = await ReadAsync(open, scope, actor, token);
                if (first.Pending == pending && first.Waits == 1 && (!shape.Job || JobEntries.Count > prior)) break;
                await Task.Delay(20, token);
            } while (true);
            if (first.TerminalRevision is not null || first.Protected != 0 || !ExpectedEntries())
                throw new InvalidOperationException($"{name} did not reach one live occurrence with its original pending rows.");
            Console.WriteLine($"ok {name} has {first.Pending} pending inbox rows and one event subscription before the winner");

            var sent = await SignalAsync(ingress, scope, actor, "win-" + name, shape.Name, token);
            if (sent.Outcome != Contract.AdmissionOutcome.Accepted)
                throw new InvalidOperationException($"{name} event was refused ({sent.Outcome}).");
            Contract.ActorView? view;
            do
            {
                view = await reads.GetAsync(scope, actor, token);
                if (view is { Header.Status: not Contract.ActorStatus.Running }) break;
                await Task.Delay(20, token);
            } while (true);

            var after = await ReadAsync(open, scope, actor, token);
            // Durable commits the Event before the explicit terminal step; the threshold winner ends in its Event turn.
            var terminalRevision = first.Revision + (mode == Modes.Durable && shape.Outcome != End.Threshold ? 2 : 1);
            var faulted = shape.Outcome == End.Fault;
            if (!MatchesEnd(view, faulted) || after != new Checkpoint(terminalRevision, terminalRevision, 0, 0, 0) || !ExpectedEntries())
                throw new InvalidOperationException($"Expected {name} to end once with no pending rows, protection, wait or repeated worker entry. " +
                    $"Got {view!.Header.Status}, parked={view.Park is not null}, {after} ({view.Header.Fault}).");
            endedRuns.Add(new(actor, name, shape.Name, after.Revision, faulted));
            Console.WriteLine($"ok {name} ended {view!.Header.Status} at revision {after.Revision}, with no pending rows, wait, protection or job replay");

            bool ExpectedEntries() => JobEntries.Count == prior + (shape.Job ? 1 : 0) && JobEntries.Values.All(count => count == 1);
        }
        return [.. endedRuns];
    }

    internal static async Task VerifyReopenAsync(Func<KernelDb> open, Contract.BoundScope scope,
        Contract.IIngress ingress, Contract.IActorReads reads, Ended[] endedRuns, CancellationToken token)
    {
        var count = JobEntries.Count;
        foreach (var end in endedRuns)
        {
            // A new ingress operation can be admitted or refused for the terminated run. It cannot deliver again.
            _ = await SignalAsync(ingress, scope, end.Actor, "late-" + end.Case, end.Event, token);
        }
        // Independent later work crosses the same owner after the late sends.
        var runtime = new WorkflowRuntime(ingress, reads);
        var admitted = await runtime.StartAsync(scope, "after-finished-recall", NativeExecutionModel.Start("finish-timer-only"), cancellationToken: token);
        if (admitted is not { Outcome: Contract.AdmissionOutcome.Accepted, Actor: { } control })
            throw new InvalidOperationException("The replacement did not admit its independent progress control.");
        while ((await ReadAsync(open, scope, control, token)).Waits != 1) await Task.Delay(20, token);
        if ((await SignalAsync(ingress, scope, control, "finish-replacement-control", "finish-timer-only", token)).Outcome != Contract.AdmissionOutcome.Accepted)
            throw new InvalidOperationException("The replacement's control event was not admitted.");
        while ((await reads.GetAsync(scope, control, token))?.Header.Status == Contract.ActorStatus.Running) await Task.Delay(20, token);
        if ((await reads.GetAsync(scope, control, token))?.Header.Status != Contract.ActorStatus.Finished)
            throw new InvalidOperationException("The replacement did not complete its independent control.");
        foreach (var end in endedRuns)
        {
            if (!MatchesEnd(await reads.GetAsync(scope, end.Actor, token), end.Faulted) ||
                await ReadAsync(open, scope, end.Actor, token) != new Checkpoint(end.Revision, end.Revision, 0, 0, 0))
                throw new InvalidOperationException("A late delivery changed a terminal run on the replacement owner.");
        }
        if (JobEntries.Count != count || JobEntries.Values.Any(entries => entries != 1))
            throw new InvalidOperationException("A terminal run's job re-entered on the replacement owner.");
        Console.WriteLine($"ok all {endedRuns.Length} terminal runs survive late distinct events and an independent completion after reopen");
    }

    private static bool MatchesEnd(Contract.ActorView? view, bool faulted)
    {
        if (view is not { Park: null, Header.EndedAt: not null }) return false;
        if (!faulted) return view.Header.Status == Contract.ActorStatus.Finished;
        if (view.Header.Status != Contract.ActorStatus.Faulted) return false;
        using var data = JsonDocument.Parse(view.Header.TypeData);
        return data.RootElement.TryGetProperty("SubStatus", out var code) && code.GetString() == FaultCode;
    }

    private static ValueTask<Contract.Admission> SignalAsync(Contract.IIngress ingress, Contract.BoundScope scope,
        Contract.ActorRef actor, string operation, string name, CancellationToken token) =>
        ingress.SendAsync(scope, new Contract.Target.Ref(actor), operation, NativeKinds.Resume,
            Json.Write(new ResumeStimulus(name)), cancellationToken: token);

    private static async Task<Checkpoint> ReadAsync(Func<KernelDb> open, Contract.BoundScope scope, Contract.ActorRef actor,
        CancellationToken token)
    {
        await using var db = open();
        return await db.Database.SqlQuery<Checkpoint>($"""
            SELECT i."Revision", i."FoundationTerminalRevision" AS "TerminalRevision",
                CAST((SELECT COUNT(*) FROM "Messages" m WHERE m."Target" = i."Id" AND m."Partition" = i."Partition" AND NOT m."Done") AS integer) AS "Pending",
                CAST((SELECT COUNT(*) FROM "FoundationProtectedTimedJobs" p WHERE p."Actor" = i."Id") AS integer) AS "Protected",
                CAST((SELECT COUNT(*) FROM "Subscriptions" s WHERE s."Instance" = i."Id") AS integer) AS "Waits"
            FROM "Instances" i WHERE i."FoundationReference" = {actor.Id} AND i."FoundationTenant" = {scope.Tenant}
            """).SingleOrDefaultAsync(token) ?? new(0, null, 0, 0, 0);
    }

    public sealed class HeldJob : Activity<string>
    {
        protected override async ValueTask<Transition> ExecuteAsync(ActivityContext context)
        {
            JobEntries.AddOrUpdate(context.EffectKey, 1, (_, count) => count + 1);
            await Task.Delay(Timeout.Infinite, context.CancellationToken);
            return Complete("unreachable");
        }
    }
}
