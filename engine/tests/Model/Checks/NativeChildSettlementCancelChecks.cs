using System.Collections.Concurrent;
using System.Text.Json;
using Elsa.Workflows.Engine.Durable;
using Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using ActorCore = Elsa.Actors.Core;
using Contract = Elsa.Workflows.Engine.Core;
using WorkflowRuntime = Elsa.Workflows.Engine.Model.WorkflowActors.WorkflowRuntime;

namespace Elsa.Workflows.Engine.Model.Checks;

/// <summary>
/// #6923: a step's Cancel in the turn that consumes a child's final notice. That turn closes the settled child's registry
/// entry, so the run's cascade names the children that remain, or none. The run ends Cancelled, the cascade terminates the
/// remaining children, the settled child stays Finished and nothing after the Cancel runs, before and after a cold restart.
/// A child that the cancelling turn itself starts and waits for never starts and leaves no record. One it does not wait for runs.
/// </summary>
internal static class NativeChildSettlementCancelChecks
{
    private const string ChildA = "settle-cancel-child-a";
    private const string ChildB = "settle-cancel-child-b";
    private const string Residual = "settle-cancel-residual";
    private const string AllSettled = "settle-cancel-all-settled";
    private const string Timed = "settle-cancel-timed";
    private const string Detached = "settle-cancel-detached";
    private const string StartsFirst = "settle-cancel-starts-first";
    private const string StartsLater = "settle-cancel-starts-later";
    private const string SettlesAndStarts = "settle-cancel-settles-and-starts";
    private const string JobResult = "settle-cancel-job-result";
    private const string StartsGate = "settle-cancel-starts-go";
    private const string ReleaseA = "settle-cancel-release-a";
    private const string ReleaseB = "settle-cancel-release-b";
    private const string Refusal = "The root owner cannot persist this batch without dropping effects.";
    private static int _signals;
    private static readonly string[] Markers =
        ["settle-cancel-residual-after", "settle-cancel-residual-downstream", "settle-cancel-all-after", "settle-cancel-timed-after", "settle-cancel-starts-after", "settle-cancel-job-result-after"];

    internal static void AddTo(WorkflowRegistry registry) => registry
        .Add(Wf.Workflow(ChildA, TestWf.Sequence("child", Wait("wait", ReleaseA), Wf.SetOutput("return", "value", "a"))))
        .Add(Wf.Workflow(ChildB, TestWf.Sequence("child", Wait("wait", ReleaseB), Wf.SetOutput("return", "value", "b"))))
        .Add(Wf.Workflow(Residual, TestWf.Sequence("steps",
            TestWf.Parallel("branches", null,
                TestWf.Dispatch("dispatch-a", ChildA, wait: true),
                TestWf.Sequence("cancelling", TestWf.Dispatch("dispatch-b", ChildB, wait: true),
                    TestWf.Node<NativeLeafCancelChecks.CancelStep>("cancel"), TestWf.Node<Marker>(Markers[0]))),
            TestWf.Node<Marker>(Markers[1]))))
        .Add(Wf.Workflow(AllSettled, TestWf.Sequence("steps", TestWf.Dispatch("dispatch-b", ChildB, wait: true),
            TestWf.Node<NativeLeafCancelChecks.CancelStep>("cancel"), TestWf.Node<Marker>(Markers[2]))))
        .Add(Wf.Workflow(Timed, TestWf.Parallel("branches", null,
            TestWf.Sequence("cancelling", TestWf.Dispatch("dispatch-b", ChildB, wait: true),
                TestWf.Node<NativeLeafCancelChecks.CancelStep>("cancel"), TestWf.Node<Marker>(Markers[3])),
            TestWf.Job<NativeLeafCancelChecks.HeldJob>("job", TimeSpan.FromMinutes(5)),
            TestWf.Delay("timer", 600_000))))
        .Add(Wf.Workflow(Detached, Wf.SetOutput("return", "value", "detached")))
        .Add(Wf.Workflow(StartsFirst, TestWf.Sequence("steps", StartAndCancel(), TestWf.Node<Marker>(Markers[4]))))
        .Add(Wf.Workflow(StartsLater, TestWf.Parallel("outer", null,
            TestWf.Dispatch("dispatch-b", ChildB, wait: true),
            TestWf.Sequence("steps", Wait("go-wait", StartsGate), StartAndCancel(), TestWf.Node<Marker>(Markers[4])))))
        .Add(Wf.Workflow(SettlesAndStarts, TestWf.Sequence("steps", TestWf.Dispatch("dispatch-b", ChildB, wait: true),
            StartAndCancel(), TestWf.Node<Marker>(Markers[4]))))
        .Add(Wf.Workflow(JobResult, TestWf.Parallel("branches", null,
            TestWf.Dispatch("dispatch-b", ChildB, wait: true),
            TestWf.Job<NativeLeafCancelChecks.HeldJob>("held", TimeSpan.FromMinutes(5)),
            TestWf.Sequence("cancelling", TestWf.Job<ReleasedJob>("job", TimeSpan.FromMinutes(5)),
                TestWf.Node<NativeLeafCancelChecks.CancelStep>("cancel"), TestWf.Node<Marker>(Markers[5])))));

    // One turn starts a child it waits for and one it does not, then cancels the run.
    private static Node StartAndCancel() => TestWf.Parallel("branches", null,
        TestWf.Dispatch("dispatch-a", ChildA, wait: true), TestWf.Dispatch("dispatch-detached", Detached, wait: false),
        TestWf.Node<NativeLeafCancelChecks.CancelStep>("cancel"));

    /// <summary>What the first owner committed, for the fresh owner to find unchanged.</summary>
    internal sealed record Started(Run Residual, Run AllSettled, Run Timed, Run StartsFirst, Run StartsLater, Run SettlesAndStarts,
        Run JobResult)
    {
        internal Run[] Runs => [Residual, AllSettled, Timed, StartsFirst, StartsLater, SettlesAndStarts, JobResult];
    }

    internal sealed record Run(ActorCore.ActorRef Parent, long Revision, (ActorCore.ActorRef Child, ActorCore.ActorStatus Status, long Revision)[] Children);

    /// <summary>On the first owner: each run's child settles, and the turn that takes its final notice cancels the run.</summary>
    internal static async Task<Started> StartAsync(Func<EngineDb> open, ActorCore.BoundScope scope, ActorCore.IIngress ingress,
        Contract.IActorReads reads, CancellationToken token)
    {
        CheckGuards();
        var runtime = new WorkflowRuntime(ingress, reads);

        // B finishes while A still runs: the cascade names A alone.
        var residual = await StartRunAsync(runtime, scope, Residual, token);
        var children = await ChildrenAsync(open, scope, reads, residual, 2, token);
        var (a, b) = (children[ChildA], children[ChildB]);
        await ResumeAsync(ingress, scope, b, ReleaseB, token);
        await RequireCancelledAsync(open, scope, reads, residual, "a step that cancels as one of two children settles", token);
        await RequireChildAsync(reads, scope, residual, a, ActorCore.ActorStatus.Cancelled, "the cascade's Terminate ends the remaining child Cancelled", token);
        await RequireChildAsync(reads, scope, residual, b, ActorCore.ActorStatus.Finished, "the settled child stays Finished", token);

        // The only child finishes in the cancelling turn: the cascade names no child.
        var allSettled = await StartRunAsync(runtime, scope, AllSettled, token);
        var only = (await ChildrenAsync(open, scope, reads, allSettled, 1, token))[ChildB];
        await ResumeAsync(ingress, scope, only, ReleaseB, token);
        await RequireCancelledAsync(open, scope, reads, allSettled, "a step that cancels as the run's only child settles", token);
        await RequireChildAsync(reads, scope, allSettled, only, ActorCore.ActorStatus.Finished, "the only child stays Finished", token);

        // The cancelling turn also settles the run's timed job and recalls its timer, in the commit that takes the notice.
        var timed = await StartRunAsync(runtime, scope, Timed, token);
        var timedChild = (await ChildrenAsync(open, scope, reads, timed, 1, token))[ChildB];
        while (await PendingAsync(open, scope, timed, token) != 3) await Task.Delay(25, token);
        await ResumeAsync(ingress, scope, timedChild, ReleaseB, token);
        await RequireCancelledAsync(open, scope, reads, timed,
            "a step that cancels as a child settles, beside a running timed job and a pending timer", token);
        await RequireChildAsync(reads, scope, timed, timedChild, ActorCore.ActorStatus.Finished, "the timed run's child stays Finished", token);

        // The cancelling turn starts a child, as the run's first turn and beside a child an earlier turn started.
        var startsFirst = await StartRunAsync(runtime, scope, StartsFirst, token);
        await RequireCancelledAsync(open, scope, reads, startsFirst, "a step that cancels in the first turn, which also starts a child", token);
        await RequireStartedAsync(open, scope, startsFirst, children: 0, detached: 1, token);

        var startsLater = await StartRunAsync(runtime, scope, StartsLater, token);
        var earlier = (await ChildrenAsync(open, scope, reads, startsLater, 1, token))[ChildB];
        while (await SubscriptionsAsync(open, scope, startsLater, token) != 1) await Task.Delay(25, token);
        await ResumeAsync(ingress, scope, startsLater, StartsGate, token);
        await RequireCancelledAsync(open, scope, reads, startsLater, "a step that cancels in a later turn, which also starts a child", token);
        await RequireChildAsync(reads, scope, startsLater, earlier, ActorCore.ActorStatus.Cancelled, "the cascade's Terminate ends the child an earlier turn started", token);
        await RequireStartedAsync(open, scope, startsLater, children: 1, detached: 2, token);

        // The turn that takes a child's final notice starts the next one.
        var settlesAndStarts = await StartRunAsync(runtime, scope, SettlesAndStarts, token);
        var settled = (await ChildrenAsync(open, scope, reads, settlesAndStarts, 1, token))[ChildB];
        await ResumeAsync(ingress, scope, settled, ReleaseB, token);
        await RequireCancelledAsync(open, scope, reads, settlesAndStarts, "a step that cancels as one child settles and another starts", token);
        await RequireStartedAsync(open, scope, settlesAndStarts, children: 1, detached: 3, token);

        // The cancelling turn takes a timed job's result, while a child and another timed job still run.
        var jobResult = await StartRunAsync(runtime, scope, JobResult, token);
        var beside = (await ChildrenAsync(open, scope, reads, jobResult, 1, token))[ChildB];
        ReleasedJob.Release.SetResult();
        await RequireCancelledAsync(open, scope, reads, jobResult, "a step that cancels on a job's result, beside a running child and job", token);
        await RequireChildAsync(reads, scope, jobResult, beside, ActorCore.ActorStatus.Cancelled, "the cascade's Terminate ends the child beside the job", token);

        RequireNoMarker();
        return new(await SnapshotAsync(open, scope, reads, residual, [a, b], token),
            await SnapshotAsync(open, scope, reads, allSettled, [only], token),
            await SnapshotAsync(open, scope, reads, timed, [timedChild], token),
            await SnapshotAsync(open, scope, reads, startsFirst, [], token),
            await SnapshotAsync(open, scope, reads, startsLater, [earlier], token),
            await SnapshotAsync(open, scope, reads, settlesAndStarts, [settled], token),
            await SnapshotAsync(open, scope, reads, jobResult, [beside], token));
    }

    /// <summary>On a fresh owner: every run and child is as the first owner left it, and a late signal changes nothing.</summary>
    internal static async Task VerifyAsync(Func<EngineDb> open, ActorCore.BoundScope scope, ActorCore.IIngress ingress,
        Contract.IActorReads reads, Started started, CancellationToken token)
    {
        await RequireUnchangedAsync("after the cold restart");
        // A was cancelled by the cascade and B finished: neither takes its release again.
        var (a, _, _) = started.Residual.Children[0];
        await ResumeAsync(ingress, scope, a, ReleaseA, token, mayRefuse: true);
        foreach (var run in new[] { started.Residual, started.AllSettled, started.Timed })
            await ResumeAsync(ingress, scope, run.Children[^1].Child, ReleaseB, token, mayRefuse: true);
        await Task.Delay(250, token);
        await RequireUnchangedAsync("after a late signal to each child");
        Console.WriteLine("ok the fresh owner finds the cancelled runs, their children and their cleared registries unchanged, and a late signal changes nothing");

        async Task RequireUnchangedAsync(string when)
        {
            foreach (var run in started.Runs)
            {
                var now = await SnapshotAsync(open, scope, reads, run.Parent, [.. run.Children.Select(child => child.Child)], token);
                if (now.Revision != run.Revision || !now.Children.SequenceEqual(run.Children))
                    throw new InvalidOperationException($"A run cancelled as its child settled changed {when}.");
            }
            await RequireStartedAsync(open, scope, started.StartsFirst.Parent, children: 0, detached: 3, token);
            await RequireStartedAsync(open, scope, started.StartsLater.Parent, children: 1, detached: 3, token);
            await RequireStartedAsync(open, scope, started.SettlesAndStarts.Parent, children: 1, detached: 3, token);
            RequireNoMarker();
        }
    }

    /// <summary>The children stored under the run, and the detached runs that finished so far.</summary>
    private static async Task RequireStartedAsync(Func<EngineDb> open, ActorCore.BoundScope scope, ActorCore.ActorRef run, int children,
        int detached, CancellationToken token)
    {
        await using var db = open();
        var stored = await db.Database.SqlQuery<int>($"""
            SELECT CAST(count(*) AS integer) AS "Value" FROM "elsa_engine_actor" child
            JOIN "elsa_engine_actor" parent ON child."Parent" = parent."Id" AND child."Tenant" = parent."Tenant"
            WHERE parent."Reference" = {run.Id} AND parent."Tenant" = {scope.Tenant}
            """).SingleAsync(token);
        if (stored != children)
            throw new InvalidOperationException($"Expected {children} children under the cancelled run, found {stored}.");
        var finished = (int)InstanceStatus.Finished;
        while (await db.Database.SqlQuery<int>($"""
            SELECT CAST(count(*) AS integer) AS "Value" FROM "elsa_engine_actor"
            WHERE "Tenant" = {scope.Tenant} AND "Parent" IS NULL AND "Status" = {finished} AND "Header" LIKE {"%" + Detached + "%"}
            """).SingleAsync(token) != detached) await Task.Delay(25, token);
        Console.WriteLine("ok a child the cancelling turn starts and waits for leaves no record, and one it does not wait for runs");
    }

    /// <summary>The run and its children: Cancelled with no Park, wait, pending input, registry or open cascade.</summary>
    private static async Task<Run> SnapshotAsync(Func<EngineDb> open, ActorCore.BoundScope scope, Contract.IActorReads reads,
        ActorCore.ActorRef parent, ActorCore.ActorRef[] children, CancellationToken token)
    {
        // The ended run settles the notice of the child its cascade terminated.
        foreach (var actor in children.Prepend(parent))
            while (await PendingAsync(open, scope, actor, token) != 0) await Task.Delay(25, token);
        var view = await reads.GetAsync(scope, parent, token);
        if (view is not { Header.Status: ActorCore.ActorStatus.Cancelled, Park: null } || await RegistryAsync(open, scope, parent, token) is not null ||
            await OpenCascadesAsync(open, parent, token) != 0 || await PendingAsync(open, scope, parent, token) != 0 ||
            await SubscriptionsAsync(open, scope, parent, token) != 0)
            throw new InvalidOperationException($"Expected the run Cancelled with a cleared registry, got {view?.Header.Status} ({view?.Header.Fault}).");
        var ended = new List<(ActorCore.ActorRef, ActorCore.ActorStatus, long)>();
        foreach (var child in children)
        {
            var seen = await reads.GetAsync(scope, child, token);
            if (seen is not { Park: null, Header.Status: ActorCore.ActorStatus.Cancelled or ActorCore.ActorStatus.Finished } ||
                seen.Header.Parent != parent || await PendingAsync(open, scope, child, token) != 0)
                throw new InvalidOperationException($"Expected an ended child with no pending input, got {seen?.Header.Status}.");
            ended.Add((child, seen.Header.Status, await RevisionAsync(open, scope, child, token)));
        }
        return new(parent, await RevisionAsync(open, scope, parent, token), [.. ended]);
    }

    private static void RequireNoMarker()
    {
        if (Markers.FirstOrDefault(Marker.Ran.ContainsKey) is { } ran)
            throw new InvalidOperationException($"The step {ran} ran after its run's Cancel.");
    }

    private static async Task RequireCancelledAsync(Func<EngineDb> open, ActorCore.BoundScope scope, Contract.IActorReads reads,
        ActorCore.ActorRef run, string description, CancellationToken token)
    {
        var view = await EventuallyAsync(async () => await reads.GetAsync(scope, run, token) is { Header.Status: not ActorCore.ActorStatus.Running } ended
            ? ended : null, token);
        if (view is not { Header.Status: ActorCore.ActorStatus.Cancelled, Park: null })
            throw new InvalidOperationException(
                $"Expected {description} to end the run Cancelled, got {view.Header.Status} at revision {await RevisionAsync(open, scope, run, token)} ({view.Header.Fault}).");
        if (await RegistryAsync(open, scope, run, token) is { } registry)
            throw new InvalidOperationException($"The run cancelled as its child settled kept the registry {registry}.");
        while (await OpenCascadesAsync(open, run, token) != 0 || await PendingAsync(open, scope, run, token) != 0) await Task.Delay(25, token);
        RequireNoMarker();
        Console.WriteLine($"ok {description} ends the run Cancelled with no Park, a cleared registry and no later step");
    }

    private static async Task RequireChildAsync(Contract.IActorReads reads, ActorCore.BoundScope scope, ActorCore.ActorRef parent,
        ActorCore.ActorRef child, ActorCore.ActorStatus expected, string description, CancellationToken token)
    {
        var view = await EventuallyAsync(async () => await reads.GetAsync(scope, child, token) is { Header.Status: not ActorCore.ActorStatus.Running } ended
            ? ended : null, token);
        if (view is not { Park: null } || view.Header.Status != expected || view.Header.Parent != parent)
            throw new InvalidOperationException($"Expected that {description}, got {view.Header.Status} ({view.Header.Fault}).");
        Console.WriteLine("ok " + description);
    }

    /// <summary>The run's running children by workflow, once it has registered all of them.</summary>
    private static async Task<Dictionary<string, ActorCore.ActorRef>> ChildrenAsync(Func<EngineDb> open, ActorCore.BoundScope scope,
        Contract.IActorReads reads, ActorCore.ActorRef parent, int count, CancellationToken token)
    {
        while (true)
        {
            string[] references;
            await using (var db = open())
                references = await db.Database.SqlQuery<string>($"""
                    SELECT child."Reference" AS "Value" FROM "elsa_engine_actor" child
                    JOIN "elsa_engine_actor" parent ON child."Parent" = parent."Id" AND child."Tenant" = parent."Tenant"
                    WHERE parent."Reference" = {parent.Id} AND parent."Tenant" = {scope.Tenant}
                    """).ToArrayAsync(token);
            var children = new Dictionary<string, ActorCore.ActorRef>();
            foreach (var reference in references)
            {
                var child = new ActorCore.ActorRef(reference);
                if (await reads.GetAsync(scope, child, token) is not { Header.Status: ActorCore.ActorStatus.Running } view ||
                    await SubscriptionsAsync(open, scope, child, token) != 1) continue;
                using var header = JsonDocument.Parse(view.Header.TypeData);
                children[header.RootElement.GetProperty("Workflow").GetString()!] = child;
            }
            if (children.Count == count && ChildRegistry.Read(await RegistryAsync(open, scope, parent, token)).Count == count) return children;
            await Task.Delay(25, token);
        }
    }

    private static async Task<ActorCore.ActorRef> StartRunAsync(WorkflowRuntime runtime, ActorCore.BoundScope scope, string workflow,
        CancellationToken token)
    {
        var admission = await runtime.StartAsync(scope, workflow, NativeExecutionModel.Start(workflow), cancellationToken: token);
        return admission is { Outcome: ActorCore.AdmissionOutcome.Accepted, Actor: { } actor }
            ? actor
            : throw new InvalidOperationException($"{workflow} was not admitted: {admission}.");
    }

    private static async Task ResumeAsync(ActorCore.IIngress ingress, ActorCore.BoundScope scope, ActorCore.ActorRef run, string name,
        CancellationToken token, bool mayRefuse = false)
    {
        var sent = await ingress.SendAsync(scope, new ActorCore.Target.Ref(run), $"resume-{name}-{Interlocked.Increment(ref _signals)}", NativeKinds.Resume,
            Json.Write(new ResumeStimulus(name)), cancellationToken: token);
        if (!mayRefuse && sent.Outcome != ActorCore.AdmissionOutcome.Accepted)
            throw new InvalidOperationException($"The {name} event was not admitted: {sent}.");
    }

    private static async Task<string?> RegistryAsync(Func<EngineDb> open, ActorCore.BoundScope scope, ActorCore.ActorRef run, CancellationToken token)
    {
        await using var db = open();
        return (await db.Database.SqlQuery<string?>($"""
            SELECT "Children" AS "Value" FROM "elsa_engine_actor" WHERE "Reference" = {run.Id} AND "Tenant" = {scope.Tenant}
            """).ToListAsync(token)).Single();
    }

    private static async Task<int> OpenCascadesAsync(Func<EngineDb> open, ActorCore.ActorRef run, CancellationToken token)
    {
        await using var db = open();
        return await db.Database.SqlQuery<int>($"""
            SELECT CAST(count(*) AS integer) AS "Value" FROM "elsa_engine_child_cascade" WHERE "Reference" = {run.Id}
            """).SingleAsync(token);
    }

    private static async Task<int> SubscriptionsAsync(Func<EngineDb> open, ActorCore.BoundScope scope, ActorCore.ActorRef run,
        CancellationToken token)
    {
        await using var db = open();
        return await db.Database.SqlQuery<int>($"""
            SELECT CAST(count(*) AS integer) AS "Value" FROM "elsa_engine_subscription" wait
            JOIN "elsa_engine_actor" run ON wait."Actor" = run."Id"
            WHERE run."Reference" = {run.Id} AND run."Tenant" = {scope.Tenant}
            """).SingleAsync(token);
    }

    // The run's unfinished inbox rows: a child's notice, a cascade control, a job ticket and deadline, or a timer.
    private static async Task<int> PendingAsync(Func<EngineDb> open, ActorCore.BoundScope scope, ActorCore.ActorRef run,
        CancellationToken token)
    {
        await using var db = open();
        return await db.Database.SqlQuery<int>($"""
            SELECT CAST(count(*) AS integer) AS "Value" FROM "elsa_engine_message" pending
            JOIN "elsa_engine_actor" run ON pending."Target" = run."Id"
            WHERE run."Reference" = {run.Id} AND run."Tenant" = {scope.Tenant} AND NOT pending."Done"
            """).SingleAsync(token);
    }

    private static async Task<long> RevisionAsync(Func<EngineDb> open, ActorCore.BoundScope scope, ActorCore.ActorRef run,
        CancellationToken token)
    {
        await using var db = open();
        return await db.Database.SqlQuery<long>($"""
            SELECT "Revision" AS "Value" FROM "elsa_engine_actor" WHERE "Reference" = {run.Id} AND "Tenant" = {scope.Tenant}
            """).SingleAsync(token);
    }

    public sealed class ReleasedJob : Activity<string>
    {
        internal static readonly TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override async ValueTask<Transition> ExecuteAsync(TestContext context)
        {
            await Release.Task.WaitAsync(context.CancellationToken);
            return Complete("released");
        }
    }

    private static Node Wait(string id, string name) => TestWf.Node<Event>(id, ("EventName", name), ("CanStartWorkflow", false));

    private static async Task<T> EventuallyAsync<T>(Func<Task<T?>> read, CancellationToken token) where T : class
    {
        while (true)
        {
            if (await read() is { } result) return result;
            await Task.Delay(25, token);
        }
    }

    /// <summary>
    /// The rule both guards apply, on envelopes built here: a cancelling turn's cascade names, in order, the stored
    /// registry without the children whose final notice the turn consumes. Dispatch checks the outcome it hands the
    /// store; the writer checks the commit against the rows it decoded, and an operator's Terminate keeps the whole registry.
    /// </summary>
    internal static void CheckGuards()
    {
        const string parent = "parent-actor";
        CreationAddress a = new("child-a", 1), b = new("child-b", 1), stranger = new("child-c", 1);
        var stored = ChildRegistry.Write([a, b]);
        var previous = new InstanceRow(parent, "model", "definition", InstanceStatus.Running, "{}", 1, null, Children: stored, Creation: 1);
        var next = previous with { Status = InstanceStatus.Cancelled, Revision = 2, Children = null };

        Message Notice(CreationAddress child, bool final = true, string target = parent, long targetCreation = 1) =>
            FoundationChildNotice.Create(new InstanceRow(child.Id, "model", "definition", final ? InstanceStatus.Finished : InstanceStatus.Faulted,
                "{}", 3, target, Creation: child.Creation, ParentCreation: targetCreation), null, final);
        CascadeCommit? Cascade(params CreationAddress[] children) => children.Length == 0 ? null : new(new CascadeRegistry([], [.. children]));

        // Dispatch: the outcome a model's own Cancelled end hands the store.
        bool Dispatches(string? registry, Message[] consumed, CreationAddress[] cascade, bool durable = true) =>
            ActorAdapter.CascadesResidualChildren(new TurnOutcome(parent)
            {
                Row = next, Consumed = [.. consumed.Select(message => new Delivery(message, 1) { Durable = durable })],
                FoundationCascade = Cascade(cascade)
            }, previous with { Children = registry }, next);
        Require(Dispatches(stored, [Notice(b)], [a]), "dispatch accepts a cascade over the child whose sibling's final notice the turn consumes");
        Require(Dispatches(ChildRegistry.Write([b]), [Notice(b)], []), "dispatch accepts no child cascade when the turn consumes the only child's final notice");
        Require(Dispatches(stored, [], [a, b]), "dispatch accepts the whole registry when the turn consumes no notice");
        Require(!Dispatches(stored, [], [a]), "dispatch refuses a cascade that omits a child whose notice the turn did not consume");
        Require(!Dispatches(stored, [Notice(b, final: false)], [a]), "dispatch refuses a cascade that omits a child on a non-final notice");
        Require(!Dispatches(stored, [Notice(b)], [a], durable: false), "dispatch refuses a cascade that omits a child on a notice that is no row");
        Require(!Dispatches(stored, [Notice(b, target: "another-parent")], [a]) && !Dispatches(stored, [Notice(b, targetCreation: 2)], [a]),
            "dispatch refuses a cascade that omits a child on a notice for another parent or creation");
        Require(!Dispatches(stored, [Notice(b)], [a, stranger]) && !Dispatches(stored, [Notice(b)], [stranger]),
            "dispatch refuses a cascade naming a child the stored registry does not hold");
        Require(!Dispatches(stored, [Notice(b)], []) && !Dispatches(stored, [], [b, a]),
            "dispatch refuses a cascade that drops a remaining child or reorders the registry");

        // The writer: the same commit against the stored registry and the notices it decoded from their rows.
        var root = new EfStore.WorkerRoot("tenant", "parent-reference", parent, 0, "fingerprint");
        Func<string, string> handle = seed => "handle:" + seed;
        Message Decoded(CreationAddress child, bool final = true) => Notice(child, final) with { FoundationRootChildNotice = true };
        EfStore.RootChildEffects Effects(params CreationAddress[] terminated) => new(root.Reference, null, [],
            terminated.Length == 0 ? [] : [.. CascadeProtocol.Page(next, new([], [.. terminated]), 0, next.Revision).Sent
                .Where(message => message.Kind == Kinds.Terminate).Select(message => message with { Id = handle("cascade:" + message.Id) })],
            null, null);
        EfStore.RootChildEffects? Writes(string? registry, Message[] consumed, CreationAddress[] cascade, EfStore.RootChildEffects? effects) =>
            EfStore.WithSettledChildCascade(root, next, registry, consumed, Cascade(cascade), effects, handle);
        bool Refuses(Func<object?> write)
        {
            try { write(); return false; }
            catch (NotSupportedException error) when (error.Message == Refusal) { return true; }
        }

        Require(Writes(stored, [Decoded(b)], [a], Effects(a)) is { Cascade: null, Inputs: [var terminate] } && terminate.Target.Id == a.Id,
            "the writer accepts a cascade over the child whose sibling's final notice the commit consumes");
        Require(Writes(ChildRegistry.Write([b]), [Decoded(b)], [], Effects()) is { Cascade: null, Inputs: [] },
            "the writer accepts no child cascade when the commit consumes the only child's final notice");
        Require(Refuses(() => Writes(stored, [], [a], Effects(a))),
            "the writer refuses a cascade that omits a child whose notice the commit did not consume");
        Require(Refuses(() => Writes(stored, [Decoded(b, final: false)], [a], Effects(a))),
            "the writer refuses a cascade that omits a child on a non-final notice");
        Require(Refuses(() => Writes(stored, [Notice(b)], [a], Effects(a))),
            "the writer refuses a cascade that omits a child on an input it did not decode as a child notice");
        Require(Refuses(() => Writes(stored, [Decoded(b)], [a, stranger], Effects(a, stranger))) &&
            Refuses(() => Writes(stored, [Decoded(b)], [stranger], Effects(stranger))),
            "the writer refuses a cascade naming a child the stored registry does not hold");
        Require(Refuses(() => Writes(stored, [Decoded(b)], [], Effects())) && Refuses(() => Writes(stored, [], [], null)),
            "the writer refuses a Cancelled end that leaves a registered child out of its cascade");
        Require(Refuses(() => Writes(stored, [Decoded(b)], [a], Effects(b))) && Refuses(() => Writes(stored, [Decoded(b)], [a], Effects())) &&
            Refuses(() => Writes(ChildRegistry.Write([b]), [Decoded(b)], [], Effects(b))),
            "the writer refuses first-page Terminates that are not the cascade's own");

        // A cascade longer than one page keeps its cursor and the remaining registry, less the settled child.
        var many = Enumerable.Range(0, CascadeProtocol.PageLimit + 2).Select(index => new CreationAddress($"child-{index:D4}", 1)).ToArray();
        var remaining = many[1..];
        Require(Writes(ChildRegistry.Write([.. many]), [Decoded(many[0])], remaining, Effects(remaining)) is { Cascade: { } paged, Inputs.Length: CascadeProtocol.PageLimit } &&
            paged.Cursor == CascadeProtocol.PageLimit && paged.Revision == next.Revision && paged.Children.SequenceEqual(remaining),
            "the writer pages a long cascade from the registry without the settled child");
        Require(Refuses(() => Writes(ChildRegistry.Write([.. many]), [Decoded(many[0])], [.. remaining[..^1], stranger], Effects(remaining))),
            "the writer refuses a long cascade whose later page names a child the stored registry does not hold");

        // An operator's Terminate consumes no notice: its cascade is the whole stored registry.
        var current = new EfStore.RootImage(new(parent, 1), "model", "definition", "{}", new Dictionary<string, string>(), "{}", 1, 1) { Children = stored };
        Require(EfStore.WithPendingChildCascade(root, next, current, Cascade(a, b)!, Effects(a, b)) is { Cascade: null } &&
            Refuses(() => EfStore.WithPendingChildCascade(root, next, current, Cascade(a)!, Effects(a))),
            "an operator's Terminate still cascades over the whole stored registry");

        static void Require(bool passed, string description)
        {
            if (!passed) throw new InvalidOperationException("Failed: " + description);
            Console.WriteLine("ok " + description);
        }
    }

    public sealed class Marker : Activity
    {
        internal static readonly ConcurrentDictionary<string, bool> Ran = new();

        protected override ValueTask<Transition> ExecuteAsync(TestContext context)
        {
            Ran[context.NodeId] = true;
            return new(Complete());
        }
    }
}
