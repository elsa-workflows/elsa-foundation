using Kernel.EntityFramework;
using Microsoft.EntityFrameworkCore;
using Contract = Kernel.Foundation.Contracts;
using WorkflowRuntime = Kernel.WorkflowActor.WorkflowRuntime;

namespace Kernel.Native.Run;

/// <summary>
/// #6739: a step's Cancel ends its run Cancelled in the commit of that turn (FC-8). The step after it never runs and every
/// wait of the run is withdrawn, a sibling's included, so nothing the run waited for can resume it after a cold restart.
/// #6923: a job started in the turn that cancels the run gives back its generation, and a turn the writer refuses parks its
/// own run alone, so the owner's other runs keep committing, before and after the restart.
/// </summary>
internal static class NativeLeafCancelChecks
{
    private const string FirstTurn = "leaf-cancel-first-turn";
    private const string Siblings = "leaf-cancel-siblings";
    private const string WithJob = "leaf-cancel-job";
    private const string JobSameTurn = "leaf-cancel-job-same-turn";
    private const string JobSameLaterTurn = "leaf-cancel-job-same-later-turn";
    private const string SecondJob = "writer-refused-second-job";

    internal static void AddTo(WorkflowRegistry registry) => registry
        .Add(Wf.Workflow(FirstTurn, TestWf.Sequence("steps", Wf.Node<CancelStep>("cancel"), Wf.SetOutput("after", "after", "ran"))))
        .Add(Wf.Workflow(Siblings, TestWf.Parallel("branches", null,
            TestWf.Sequence("sibling", Wait("sibling-wait", "leaf-cancel-sibling"), Wf.SetOutput("sibling-after", "sibling", "ran")),
            TestWf.Sequence("cancelling", Wait("go-wait", "leaf-cancel-go"), Wf.Node<CancelStep>("cancel"),
                Wf.SetOutput("after", "after", "ran")))))
        .Add(Wf.Workflow(WithJob, TestWf.Parallel("branches", null,
            new Node("job", typeof(HeldJob)) { JobTimeout = TimeSpan.FromMinutes(5) },
            TestWf.Delay("timer", 600_000),
            TestWf.Sequence("cancelling", Wait("go-wait", "leaf-cancel-job-go"), Wf.Node<CancelStep>("cancel")))))
        .Add(Wf.Workflow(JobSameTurn, TestWf.Parallel("branches", null, TimedJob("job"), Wf.Node<CancelStep>("cancel"))))
        .Add(Wf.Workflow(JobSameLaterTurn, TestWf.Sequence("steps", Wait("go-wait", "leaf-cancel-job-same-go"),
            TestWf.Parallel("branches", null, TimedJob("job"), Wf.Node<CancelStep>("cancel")))))
        // The root job protocols keep one outstanding job, and this fixture's model does not hold the second one back: its
        // writer refuses the turn that starts it.
        .Add(Wf.Workflow(SecondJob, TestWf.Parallel("branches", null, TimedJob("first"),
            TestWf.Sequence("later", Wait("second-wait", "writer-refused-second-go"), TimedJob("second")))));

    /// <summary>The run that the writer refused, parked on the first owner, and the run waiting on its siblings.</summary>
    internal readonly record struct Started(Contract.ActorRef Waiting, Contract.ActorRef Refused);

    /// <summary>Starts both runs on the first owner: one cancels in its first turn, the other leaves two durable waits.</summary>
    internal static async Task<Started> StartAsync(Func<KernelDb> open, Contract.BoundScope scope, Contract.IIngress ingress,
        Contract.IActorReads reads, CancellationToken token)
    {
        var runtime = new WorkflowRuntime(ingress, reads);
        var first = await StartRunAsync(runtime, scope, FirstTurn, token);
        await RequireCancelledAsync(open, scope, reads, first, "a step that cancels in the run's first turn", token);

        // A cancel beside a running timed job and a pending timer settles the job and recalls the timer in its terminal commit.
        var withJob = await StartRunAsync(runtime, scope, WithJob, token);
        while (await SubscriptionsAsync(open, scope, withJob, token) != 1 || await PendingAsync(open, scope, withJob, token) != 3)
            await Task.Delay(25, token);
        await ResumeAsync(ingress, scope, withJob, "leaf-cancel-job-go", token);
        await RequireCancelledAsync(open, scope, reads, withJob, "a step that cancels beside a running timed job and a pending timer", token);
        if (await PendingAsync(open, scope, withJob, token) != 0)
            throw new InvalidOperationException("The cancelled run kept its timed job or its timer.");
        Console.WriteLine("ok the cancel settles the running timed job and recalls the pending timer");

        // A job started in the turn that cancels the run is dropped with its unsent ticket and deadline, and with the
        // generation it took, so the writer commits the Cancelled end. In the run's first turn and in a later one.
        foreach (var (workflow, gate) in new[] { (JobSameTurn, (string?)null), (JobSameLaterTurn, "leaf-cancel-job-same-go") })
        {
            var run = await StartRunAsync(runtime, scope, workflow, token);
            var description = gate is null
                ? "a step that cancels in the turn that starts the run's timed job, its first"
                : "a step that cancels in a later turn that starts the run's timed job";
            if (gate is not null)
            {
                while (await SubscriptionsAsync(open, scope, run, token) != 1) await Task.Delay(25, token);
                await ResumeAsync(ingress, scope, run, gate, token);
            }
            await RequireCancelledAsync(open, scope, reads, run, description, token);
            if (await PendingAsync(open, scope, run, token) != 0)
                throw new InvalidOperationException($"The run cancelled with {workflow} kept a job ticket or deadline.");
        }
        Console.WriteLine("ok a job dropped in the turn that cancels its run leaves no ticket or deadline");

        // The writer refuses the turn that starts a second outstanding job. That run alone is parked, at the revision of
        // its last accepted turn, and the runs after it on this owner still commit.
        var refused = await StartRunAsync(runtime, scope, SecondJob, token);
        while (await SubscriptionsAsync(open, scope, refused, token) != 1 || await PendingAsync(open, scope, refused, token) != 2)
            await Task.Delay(25, token);
        var accepted = await RevisionAsync(open, scope, refused, token);
        await ResumeAsync(ingress, scope, refused, "writer-refused-second-go", token);
        await RequireParkedAsync(open, scope, reads, refused, accepted, token);
        Console.WriteLine("ok a turn the writer refuses parks its run at its last accepted revision");

        var waiting = await StartRunAsync(runtime, scope, Siblings, token);
        while (await SubscriptionsAsync(open, scope, waiting, token) != 2) await Task.Delay(25, token);
        Console.WriteLine("ok the owner commits a later run after the refused one");
        return new(waiting, refused);
    }

    /// <summary>On a fresh owner: the cancelling branch resumes and cancels, which withdraws the sibling's wait.</summary>
    internal static async Task VerifyAsync(Func<KernelDb> open, Contract.BoundScope scope, Contract.IIngress ingress,
        Contract.IActorReads reads, Started started, CancellationToken token)
    {
        var waiting = started.Waiting;
        // The refused run stays parked on the fresh owner, which commits the other runs.
        var parkedAt = await RevisionAsync(open, scope, started.Refused, token);
        await RequireParkedAsync(open, scope, reads, started.Refused, parkedAt, token);
        await ResumeAsync(ingress, scope, waiting, "leaf-cancel-go", token);
        await RequireCancelledAsync(open, scope, reads, waiting, "a step that cancels after a cold restart, with a sibling waiting", token);

        // The withdrawn sibling wait resumes nothing: the run stays Cancelled with its terminal revision.
        var ended = await RevisionAsync(open, scope, waiting, token);
        await ResumeAsync(ingress, scope, waiting, "leaf-cancel-sibling", token, mayRefuse: true);
        await Task.Delay(250, token);
        var after = await reads.GetAsync(scope, waiting, token);
        if (after?.Header.Status != Contract.ActorStatus.Cancelled || await RevisionAsync(open, scope, waiting, token) != ended ||
            await SubscriptionsAsync(open, scope, waiting, token) != 0)
            throw new InvalidOperationException("A withdrawn sibling wait changed the cancelled run.");
        Console.WriteLine("ok a late event for a withdrawn sibling wait leaves the cancelled run unchanged");

        // The fresh owner keeps the refused run parked where the first owner left it. A Park with an outstanding job refuses
        // Terminate until the job settles (SqliteParkedOperatorChecks), so the run and its job rows stay as they are.
        await RequireParkedAsync(open, scope, reads, started.Refused, parkedAt, token);
        if (await RevisionAsync(open, scope, started.Refused, token) != parkedAt)
            throw new InvalidOperationException("The fresh owner changed the refused run.");
        Console.WriteLine("ok the refused run stays parked on the fresh owner, which commits the other runs");
    }

    /// <summary>The refused run's internal id: its job rows stay unfinished while it is parked.</summary>
    internal static async Task<string?> RefusedInstanceAsync(Func<KernelDb> open, Contract.BoundScope scope, Started started,
        CancellationToken token)
    {
        if (started == default) return null;
        await using var db = open();
        return await db.Database.SqlQuery<string>($"""
            SELECT "Id" AS "Value" FROM "Instances" WHERE "FoundationReference" = {started.Refused.Id} AND "FoundationTenant" = {scope.Tenant}
            """).SingleAsync(token);
    }

    private static async Task RequireParkedAsync(Func<KernelDb> open, Contract.BoundScope scope, Contract.IActorReads reads,
        Contract.ActorRef run, long accepted, CancellationToken token)
    {
        var view = await EventuallyAsync(async () => await reads.GetAsync(scope, run, token) is { Park: not null } parked ? parked : null, token);
        var revision = await RevisionAsync(open, scope, run, token);
        if (view.Header.Status != Contract.ActorStatus.Faulted || revision != accepted && revision != accepted + 1)
            throw new InvalidOperationException($"Expected the refused run to park after revision {accepted}, got {view.Header.Status} at {revision}.");
    }

    private static Node TimedJob(string id) => new(id, typeof(HeldJob)) { JobTimeout = TimeSpan.FromMinutes(5) };

    private static async Task<Contract.ActorRef> StartRunAsync(WorkflowRuntime runtime, Contract.BoundScope scope, string workflow,
        CancellationToken token)
    {
        var admission = await runtime.StartAsync(scope, workflow, NativeExecutionModel.Start(workflow), cancellationToken: token);
        return admission is { Outcome: Contract.AdmissionOutcome.Accepted, Actor: { } actor }
            ? actor
            : throw new InvalidOperationException($"{workflow} was not admitted: {admission}.");
    }

    private static async Task ResumeAsync(Contract.IIngress ingress, Contract.BoundScope scope, Contract.ActorRef run, string name,
        CancellationToken token, bool mayRefuse = false)
    {
        var sent = await ingress.SendAsync(scope, new Contract.Target.Ref(run), $"resume-{name}", NativeKinds.Resume,
            Kernel.Durable.Json.Write(new ResumeStimulus(name)), cancellationToken: token);
        if (!mayRefuse && sent.Outcome != Contract.AdmissionOutcome.Accepted)
            throw new InvalidOperationException($"The {name} event was not admitted: {sent}.");
    }

    private static async Task RequireCancelledAsync(Func<KernelDb> open, Contract.BoundScope scope, Contract.IActorReads reads,
        Contract.ActorRef run, string description, CancellationToken token)
    {
        var view = await EventuallyAsync(async () => await reads.GetAsync(scope, run, token) is { Header.Status: not Contract.ActorStatus.Running } ended
            ? ended : null, token);
        var outputs = await ((Contract.IActorTerminalOutputReads)reads).ReadTerminalOutputAsync(scope, run, view.Header.EndedAt ?? 0,
            includeValues: true, cancellationToken: token);
        if (view is not { Header.Status: Contract.ActorStatus.Cancelled, Park: null } || outputs?.Values is not null ||
            await SubscriptionsAsync(open, scope, run, token) != 0)
            throw new InvalidOperationException($"Expected {description} to end the run Cancelled with no output or wait, got {view.Header.Status} ({view.Header.Fault}).");
        Console.WriteLine($"ok {description} ends the run Cancelled with no output and no remaining wait");
    }

    private static async Task<int> SubscriptionsAsync(Func<KernelDb> open, Contract.BoundScope scope, Contract.ActorRef run,
        CancellationToken token)
    {
        await using var db = open();
        return await db.Database.SqlQuery<int>($"""
            SELECT CAST(count(*) AS integer) AS "Value" FROM "Subscriptions" wait
            JOIN "Instances" run ON wait."Instance" = run."Id"
            WHERE run."FoundationReference" = {run.Id} AND run."FoundationTenant" = {scope.Tenant}
            """).SingleAsync(token);
    }

    // The run's unfinished inbox rows: its job ticket and deadline, and its timer.
    private static async Task<int> PendingAsync(Func<KernelDb> open, Contract.BoundScope scope, Contract.ActorRef run,
        CancellationToken token)
    {
        await using var db = open();
        return await db.Database.SqlQuery<int>($"""
            SELECT CAST(count(*) AS integer) AS "Value" FROM "Messages" pending
            JOIN "Instances" run ON pending."Target" = run."Id"
            WHERE run."FoundationReference" = {run.Id} AND run."FoundationTenant" = {scope.Tenant} AND NOT pending."Done"
            """).SingleAsync(token);
    }

    private static async Task<long> RevisionAsync(Func<KernelDb> open, Contract.BoundScope scope, Contract.ActorRef run,
        CancellationToken token)
    {
        await using var db = open();
        return await db.Database.SqlQuery<long>($"""
            SELECT "Revision" AS "Value" FROM "Instances" WHERE "FoundationReference" = {run.Id} AND "FoundationTenant" = {scope.Tenant}
            """).SingleAsync(token);
    }

    private static Node Wait(string id, string name) => Wf.Node<Event>(id, ("EventName", name), ("CanStartWorkflow", false));

    private static async Task<T> EventuallyAsync<T>(Func<Task<T?>> read, CancellationToken token) where T : class
    {
        while (true)
        {
            if (await read() is { } result) return result;
            await Task.Delay(25, token);
        }
    }

    [Background]
    public sealed class HeldJob : Activity<string>
    {
        protected override async ValueTask<Transition> ExecuteAsync(ActivityContext context)
        {
            await Task.Delay(Timeout.Infinite, context.CancellationToken);
            return Complete("unreachable");
        }
    }

    public sealed class CancelStep : Activity
    {
        protected override ValueTask<Transition> ExecuteAsync(ActivityContext context) => new(Cancel("The step cancelled its run."));
    }
}
