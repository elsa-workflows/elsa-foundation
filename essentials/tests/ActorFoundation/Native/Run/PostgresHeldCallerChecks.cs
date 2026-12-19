using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Kernel.Durable;
using Kernel.EntityFramework;
using Kernel.Foundation.Postgres;
using Kernel.Runtime.Hosting;
using Microsoft.EntityFrameworkCore;
using Contract = Kernel.Foundation.Contracts;

namespace Kernel.Native.Run;

// K10 (#4229): on the shipped format, a root's output reaches the callers its owner holds for it, whichever turn
// consumed their delivery, and a Native workflow that ends Faulted commits, its held callers answered with that end, as
// the in-memory reference's Worker.Release does. One node runs through PostgresPreviewHostedService with held requests.
internal static class PostgresHeldCallerChecks
{
    private const string Node = "held-callers-node";
    private const long RequestTimeout = 20_000;

    internal static async Task<int> RunAsync()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(180));
        var stop = deadline.Token;
        var connection = Environment.GetEnvironmentVariable("KERNEL_PREVIEW_POSTGRES")
            ?? throw new InvalidOperationException("Supply a fresh PostgreSQL preview database.");
        var options = new DbContextOptionsBuilder<KernelDb>().UseNpgsql(connection).Options;
        KernelDb Open() => PostgresPreviewHosting.CreateShippedContext(options, WorkflowActor.WorkflowActor.ActorType, protectsStarts: false);
        await using (var db = Open())
            Require(await PostgresFixtureDatabase.IsEmptyAsync(db, stop), "the held-caller check uses an empty PostgreSQL database");
        var store = new EfStore(Open, postgres: true);
        await store.CreateAsync(1);
        await store.InstallPreviewRootSchemaAsync(stop);

        var registry = new WorkflowRegistry()
            .Add(Wf.Workflow("orders", TestWf.Sequence("main",
                PrototypeHttp.HttpEndpoint("start", "orders"),
                TestWf.Http("send", "https://partner.example/ok", expectedStatusCodes: [200]),
                PrototypeHttp.Respond("created", "created", 201))))
            .Add(Wf.Workflow("approval", TestWf.Sequence("main",
                Wf.Node<PostgresHeldDirectChecks.ApprovalSignal>("approve"),
                TestWf.Http("send", "https://partner.example/ok", expectedStatusCodes: [200]),
                PrototypeHttp.Respond("approved", "approved"))))
            .Add(Wf.Workflow("slow", TestWf.Sequence("main",
                TestWf.Http("send", "https://partner.example/slow", expectedStatusCodes: [200]),
                PrototypeHttp.Respond("late", "late"))))
            .Add(Wf.Workflow("refused", TestWf.Sequence("main",
                TestWf.Http("send", "https://partner.example/ok",
                    headers: Binding.Literal(new JsonObject { ["Authorization"] = "Bearer not-through-a-connection" })),
                PrototypeHttp.Respond("unreached", "unreached"))))
            // A fault in the turn that applies a successful job result.
            .Add(Wf.Workflow("fault-after-job", TestWf.Sequence("main",
                TestWf.Http("send", "https://partner.example/ok", expectedStatusCodes: [200]),
                TestWf.Fault("boom", Binding.Literal("deliberate"), Binding.Literal("a fault after a successful job")))))
            .Add(Wf.Workflow("faults", TestWf.Sequence("main", TestWf.Fault("boom", Binding.Literal("deliberate"), Binding.Literal("a deliberate fault")))))
            .Add(Wf.Workflow("quick", TestWf.Sequence("main", TestWf.WriteLine("done", "done"))))
            // A fault in the same first turn that issues a job.
            .Add(Wf.Workflow("fault-beside-issue", TestWf.Parallel("both", null,
                TestWf.Http("send", "https://partner.example/stuck", timeout: TimeSpan.FromSeconds(60)),
                TestWf.Fault("boom", Binding.Literal("deliberate"), Binding.Literal("a fault beside a job")))))
            // A fault in a later turn while a timed job runs.
            .Add(Wf.Workflow("fault-beside-job", TestWf.Parallel("both", null,
                TestWf.Http("send", "https://partner.example/stuck", timeout: TimeSpan.FromSeconds(60)),
                TestWf.Sequence("then", Wf.Node<PostgresHeldDirectChecks.ApprovalSignal>("approve"),
                    TestWf.Fault("boom", Binding.Literal("deliberate"), Binding.Literal("a fault beside a running job"))))))
            // The collection limit is enforced before scheduling the body.
            .Add(Wf.Workflow("many", TestWf.Sequence("main",
                TestWf.ForEach("each", Binding.Literal(new JsonArray([.. Enumerable.Range(0, 1_000).Select(i => (JsonNode?)i)])),
                    Wf.Set("step", "last", Binding.Expr("currentItem + currentIndex")))), ("last", 0)))
            .Add(Wf.Workflow("too-many",
                TestWf.ForEach("each", Binding.Literal(new JsonArray([.. Enumerable.Range(0, 1_001).Select(i => (JsonNode?)i)])),
                    TestWf.Fault("unreached", Binding.Literal("body-ran"), Binding.Literal("The body must not run.")))))
            // A Parallel that one branch completes, cancelling the other branch's running timed job: the root finishes in the
            // cancelling turn, or in a later one before the job answers.
            .Add(Wf.Workflow("cancel-finish", TestWf.Sequence("main",
                TestWf.Parallel("par", 1, TestWf.Sequence("a", Wf.Node<PostgresHeldDirectChecks.ApprovalSignal>("approve")),
                    TestWf.Http("send", "https://partner.example/stuck", timeout: TimeSpan.FromSeconds(60))),
                TestWf.WriteLine("after", "after"))))
            .Add(Wf.Workflow("cancel-later", TestWf.Sequence("main",
                TestWf.Parallel("par", 1, TestWf.Sequence("a", Wf.Node<PostgresHeldDirectChecks.ApprovalSignal>("approve")),
                    TestWf.Http("send", "https://partner.example/stuck", timeout: TimeSpan.FromSeconds(60))),
                Wf.Node<PostgresHeldDirectChecks.ApprovalSignal>("approve-again"),
                TestWf.WriteLine("after", "after"))))
            // A loop that never waits, on a host without self-sends.
            .Add(Wf.Workflow("spins", TestWf.Sequence("main", TestWf.While("forever", Binding.Literal(true), Wf.Set("step", "x", Binding.Literal(1)))), ("x", 0)));
        var routes = new HttpRoutes(registry);
        var partner = new Partner();
        // Opt out of self-sends in the model to exercise its single-turn burst limit on the shipped store.
        var actor = new WorkflowActor.WorkflowActor([new NativeExecutionModel(registry,
            new NativeExecutionOptions { SelfSends = false }.WithHttp(new NativeHttpOptions { Client = new HttpClient(partner) }))]);
        var foundation = await PostgresPreviewHosting.OpenFoundationAsync(Open, WorkflowActor.WorkflowActor.ActorType,
            PostgresPreviewHosting.CreateRequests(Open, Node, WorkflowActor.WorkflowActor.ActorType), cancellationToken: stop);
        var clock = new PostgresRootAdmission(Open, TimeSpan.FromHours(1));
        var scope = EmbeddedTenant.Bind("held-callers");
        var escalated = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var service = new PostgresPreviewHostedService(Open, Node, actor, message => escalated.TrySetResult(message),
            new() { PollInterval = TimeSpan.FromMilliseconds(20) }, requests: foundation.Requests);
        await service.StartAsync(stop);
        try
        {
            // (a) An HTTP start whose response follows a SendHttpRequest job.
            var match = HttpRouteMatcher.Match(routes, "POST", "/orders");
            var orders = await RequestAsync(new Contract.Target.Start(WorkflowActor.WorkflowActor.Start(NativeExecutionModel.Start(
                    match.Route!.Workflow, triggerNode: match.Route.Node,
                    trigger: Values.From(new HttpRequest("POST", "/orders", new JsonObject()) { RouteValues = match.Values })))),
                "orders-1", Contract.Kinds.Start, null, RequestTimeout);
            Require(Status(orders) == 201 && partner.Calls("/ok") == 1,
                "an HTTP start is answered with the response written after its SendHttpRequest job");
            Require(await SettledAsync(await RootOfAsync("orders", "orders-1", match)) is { Status: InstanceStatus.Finished },
                "the HTTP-started root commits Finished");

            // (b) A direct input whose response follows a job.
            var approval = (await foundation.SendAsync(scope, new Contract.Target.Start(Start("approval")), "approval-1", Contract.Kinds.Start,
                cancellationToken: stop)).Actor!.Value;
            var waiting = await RunningAsync(approval);
            var frame = Json.Read<NativeState>(waiting.State!).Frames.Values.Single(f => f.Node == "approve").Id;
            var approved = await RequestAsync(new Contract.Target.Ref(approval), "approve-1", CompositeSignal.Kind,
                Json.Write(new CompositeSignal(frame, "approve", "Ada")), RequestTimeout);
            Require(Status(approved) == 200 && await SettledAsync(approval) is { Status: InstanceStatus.Finished },
                "a held direct input is answered with the response written after the job it led to, and the root finishes");

            // (c) A job slower than the caller's deadline: the caller times out (504) while the root runs on and finishes.
            var slow = await RequestAsync(new Contract.Target.Start(Start("slow")), "slow-1", Contract.Kinds.Start, null, 1_000);
            Require(slow is { Error: "timeout", Status: Contract.ActorStatus.Running },
                $"a held start whose job outlasts the deadline ends with a timeout while its root runs ({Describe(slow)})");
            Require(await SettledAsync(await RootOfAsync("slow", "slow-1")) is { Status: InstanceStatus.Finished },
                "the slow root runs on after its caller timed out, and finishes");

            // (d) A job that faults its activity: the caller is answered with the Faulted end, and the root commits Faulted.
            var refused = await RequestAsync(new Contract.Target.Start(Start("refused")), "refused-1", Contract.Kinds.Start, null, RequestTimeout);
            Require(refused is { Error: null, Channel: null, Status: Contract.ActorStatus.Faulted },
                $"a held start whose job faults is answered with the Faulted end ({Describe(refused)})");
            Require(await SettledAsync(await RootOfAsync("refused", "refused-1")) is { Status: InstanceStatus.Faulted },
                "the faulted root commits Faulted");

            // A Faulted end over a successful job result commits too, with the job settled.
            var afterJob = await RequestAsync(new Contract.Target.Start(Start("fault-after-job")), "after-job-1", Contract.Kinds.Start, null, RequestTimeout);
            var afterJobImage = await SettledAsync(await RootOfAsync("fault-after-job", "after-job-1"));
            Require(afterJob is { Error: null, Status: Contract.ActorStatus.Faulted } &&
                    afterJobImage is { Status: InstanceStatus.Faulted, Jobs: null } && await PendingAsync(afterJobImage.Actor.Id) == 0,
                $"a fault in the turn that applies a successful job result commits Faulted with nothing pending ({Describe(afterJob)})");

            // (e) A plain fault at birth commits, and the node goes on with later roots.
            var faults = await RequestAsync(new Contract.Target.Start(Start("faults")), "faults-1", Contract.Kinds.Start, null, RequestTimeout);
            var faultedRoot = await RootOfAsync("faults", "faults-1");
            Require(faults is { Status: Contract.ActorStatus.Faulted } && await SettledAsync(faultedRoot) is { Status: InstanceStatus.Faulted },
                $"a workflow that faults in its first turn commits Faulted and its held caller gets that end ({Describe(faults)})");
            var view = await foundation.GetAsync(scope, faultedRoot, stop);
            Require(view is { Header.Status: Contract.ActorStatus.Faulted }, "the faulted root reads back Faulted");
            var later = (await foundation.SendAsync(scope, new Contract.Target.Start(Start("quick")), "quick-1", Contract.Kinds.Start,
                cancellationToken: stop)).Actor!.Value;
            Require(await SettledAsync(later) is { Status: InstanceStatus.Finished }, "the node goes on to finish a later root");

            // (f) A fault in the first turn beside the job it issues: no job is registered, and the root commits Faulted.
            var besideIssue = await RequestAsync(new Contract.Target.Start(Start("fault-beside-issue")), "beside-issue-1", Contract.Kinds.Start, null, RequestTimeout);
            var issued = await RootOfAsync("fault-beside-issue", "beside-issue-1");
            var issuedImage = await SettledAsync(issued);
            Require(besideIssue is { Status: Contract.ActorStatus.Faulted } && issuedImage is { Status: InstanceStatus.Faulted, Jobs: null } &&
                    await PendingAsync(issuedImage.Actor.Id) == 0,
                $"a fault in the turn that issues a job commits Faulted with no job and nothing pending ({Describe(besideIssue)}, {issuedImage?.Status})");

            // (g) A later turn faults while a timed job runs: the job's rows go in the Faulted commit, and a Delete works.
            partner.Reset();
            var besideJob = (await foundation.SendAsync(scope, new Contract.Target.Start(Start("fault-beside-job")), "beside-job-1", Contract.Kinds.Start,
                cancellationToken: stop)).Actor!.Value;
            var runningJob = await RunningAsync(besideJob);
            while (partner.Calls("/stuck") == 0) await Task.Delay(20, stop);
            var jobFrame = Json.Read<NativeState>((await RunningAsync(besideJob)).State!).Frames.Values.Single(f => f.Node == "approve").Id;
            await foundation.SendAsync(scope, new Contract.Target.Ref(besideJob), "approve-beside", CompositeSignal.Kind,
                Json.Write(new CompositeSignal(jobFrame, "approve", "Ada")), cancellationToken: stop);
            var faultedBeside = await SettledAsync(besideJob);
            Require(faultedBeside is { Status: InstanceStatus.Faulted, Jobs: null } && await PendingAsync(runningJob.Actor.Id) == 0,
                $"a fault while a timed job runs commits Faulted with the job settled and nothing pending ({faultedBeside?.Status}, {await PendingAsync(runningJob.Actor.Id)} pending)");
            // The running job stops with the end, and its own input then settles nothing at the ended root.
            for (var attempt = 0; partner.Stopped == 0; attempt++)
            {
                if (attempt == 250) throw new InvalidOperationException("The faulted root's running job was not stopped.");
                await Task.Delay(20, stop);
            }
            Require(await PendingAsync(runningJob.Actor.Id) == 0 && service.LastError is null,
                "the running job stops with the Faulted end and its late input settles nothing");
            var operators = await store.OpenSelectedRootIngressAsync(WorkflowActor.WorkflowActor.ActorType, TimeSpan.FromHours(1),
                (bound, _) => ReferenceEquals(bound, scope), stop, (bound, _) => ReferenceEquals(bound, scope));
            var selection = (await foundation.GetAsync(scope, besideJob, stop))!.Selection;
            Require((await operators.SendAsync(scope, new Contract.Target.Ref(besideJob), "delete-beside", Contract.Kinds.Delete,
                    System.Text.Json.JsonSerializer.Serialize(new Contract.OperatorCommand(selection)), cancellationToken: stop)).Outcome ==
                Contract.AdmissionOutcome.Accepted, "a selected Delete of that faulted root is admitted");
            for (var attempt = 0; await store.ReadFirstRootAsync(scope.Tenant, besideJob.Id, stop) is not null; attempt++)
            {
                if (attempt == 250) throw new InvalidOperationException("The faulted root was not retired.");
                await Task.Delay(20, stop);
            }
            Require(true, "the Delete retires it");

            // (h) The last iteration at the exact limit runs with both iteration bindings, and the next size faults.
            var many = (await foundation.SendAsync(scope, new Contract.Target.Start(Start("many")), "many-1", Contract.Kinds.Start,
                cancellationToken: stop)).Actor!.Value;
            var foreachEnd = await SettledAsync(many);
            Require(foreachEnd is { Status: InstanceStatus.Finished, State: not null } &&
                    Json.Read<NativeState>(foreachEnd.State).Variables["last"]?.GetValue<int>() == 1_998,
                "a ForEach over 1,000 items finishes in one burst with the correct final item and index");
            var tooMany = (await foundation.SendAsync(scope, new Contract.Target.Start(Start("too-many")), "too-many-1", Contract.Kinds.Start,
                cancellationToken: stop)).Actor!.Value;
            var refusedLoop = await SettledAsync(tooMany);
            using (var header = System.Text.Json.JsonDocument.Parse(refusedLoop?.TypeData ?? "{}"))
                Require(refusedLoop is { Status: InstanceStatus.Faulted } &&
                        header.RootElement.GetProperty("SubStatus").GetString() == "foreach.items.limit",
                    "a ForEach over 1,001 items faults with the collection limit before its body runs");

            // (i) A Parallel completed by its signal cancels the running timed job and finishes in the same turn: the job is
            // settled in the Finished commit, and its late input settles nothing.
            var stoppedBefore = partner.Stopped;
            var cancelFinish = (await foundation.SendAsync(scope, new Contract.Target.Start(Start("cancel-finish")), "cancel-finish-1",
                Contract.Kinds.Start, cancellationToken: stop)).Actor!.Value;
            await SignalAsync(cancelFinish, "approve", "cancel-finish-approve");
            var finishedImage = await SettledAsync(cancelFinish);
            await StoppedAsync(stoppedBefore);
            Require(finishedImage is { Status: InstanceStatus.Finished, Jobs: null } && await PendingAsync(finishedImage!.Actor.Id) == 0,
                $"a Finished end in the turn that cancels a running timed job settles it, with nothing pending ({finishedImage?.Status}, {await PendingAsync(finishedImage!.Actor.Id)} pending)");

            // (j) The same cancel, then a later turn finishes before the job would answer.
            stoppedBefore = partner.Stopped;
            var cancelLater = (await foundation.SendAsync(scope, new Contract.Target.Start(Start("cancel-later")), "cancel-later-1",
                Contract.Kinds.Start, cancellationToken: stop)).Actor!.Value;
            await SignalAsync(cancelLater, "approve", "cancel-later-approve");
            await SignalAsync(cancelLater, "approve-again", "cancel-later-again");
            var laterImage = await SettledAsync(cancelLater);
            await StoppedAsync(stoppedBefore);
            Require(laterImage is { Status: InstanceStatus.Finished, Jobs: null } && await PendingAsync(laterImage!.Actor.Id) == 0,
                $"a Finished end in a later turn settles the job an earlier turn cancelled, with nothing pending ({laterImage?.Status}, {await PendingAsync(laterImage!.Actor.Id)} pending)");

            // (k) A loop that never waits faults at the burst bound, and the node goes on.
            var spins = (await foundation.SendAsync(scope, new Contract.Target.Start(Start("spins")), "spins-1", Contract.Kinds.Start,
                cancellationToken: stop)).Actor!.Value;
            var spun = await SettledAsync(spins);
            using (var header = System.Text.Json.JsonDocument.Parse(spun?.TypeData ?? "{}"))
                Require(spun is { Status: InstanceStatus.Faulted } &&
                        header.RootElement.TryGetProperty("SubStatus", out var subStatus) && subStatus.GetString() == "native.burst.limit",
                    $"a loop that never waits faults with native.burst.limit ({spun?.Status}, {spun?.TypeData})");
            var afterSpin = (await foundation.SendAsync(scope, new Contract.Target.Start(Start("quick")), "quick-2", Contract.Kinds.Start,
                cancellationToken: stop)).Actor!.Value;
            Require(await SettledAsync(afterSpin) is { Status: InstanceStatus.Finished }, "the node goes on to finish a later root after the burst fault");

            Require(!escalated.Task.IsCompleted && service.LastError is null, "the node ran every case without a fault of its own");
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
        }
        return 0;

        async Task<Contract.Reply> RequestAsync(Contract.Target target, string id, string kind, string? payload, long timeout) =>
            await foundation.RequestAsync(scope, target, id, kind, payload, null,
                new(null, await clock.ReadReplyTimeAsync(stop) + timeout), stop);

        // A start's repeat names the root its operation started.
        async Task<Contract.ActorRef> RootOfAsync(string workflow, string id, NativeHttpRouteMatch? route = null)
        {
            var spec = route is { Route: { } start }
                ? WorkflowActor.WorkflowActor.Start(NativeExecutionModel.Start(start.Workflow, triggerNode: start.Node,
                    trigger: Values.From(new HttpRequest("POST", "/orders", new JsonObject()) { RouteValues = route.Values })))
                : Start(workflow);
            return (await foundation.SendAsync(scope, new Contract.Target.Start(spec), id, Contract.Kinds.Start, cancellationToken: stop)) is
                { Outcome: Contract.AdmissionOutcome.Duplicate, Actor: { } root } ? root : throw new InvalidOperationException($"'{id}' started no root.");
        }

        async Task<int> PendingAsync(string actorId)
        {
            await using var db = Open();
            return await db.Database.SqlQuery<int>($"""
                SELECT count(*)::integer AS "Value" FROM "Messages" WHERE "Target" = {actorId} AND NOT "Done"
                """).SingleAsync(stop);
        }

        async Task<EfStore.RootImage?> SettledAsync(Contract.ActorRef root)
        {
            for (var attempt = 0; attempt < 500; attempt++)
            {
                if (await store.ReadFirstRootAsync(scope.Tenant, root.Id, stop) is { Status: not InstanceStatus.Running } done) return done;
                await Task.Delay(20, stop);
            }
            return await store.ReadFirstRootAsync(scope.Tenant, root.Id, stop);
        }

        async Task SignalAsync(Contract.ActorRef root, string node, string id)
        {
            for (var attempt = 0; ; attempt++)
            {
                if (await store.ReadFirstRootAsync(scope.Tenant, root.Id, stop) is { Status: InstanceStatus.Running, State: { } state } &&
                    Json.Read<NativeState>(state).Frames.Values.FirstOrDefault(f => f.Node == node) is { } frame)
                {
                    var sent = await foundation.SendAsync(scope, new Contract.Target.Ref(root), id, CompositeSignal.Kind,
                        Json.Write(new CompositeSignal(frame.Id, "approve", "Ada")), cancellationToken: stop);
                    if (sent.Outcome != Contract.AdmissionOutcome.Accepted) throw new InvalidOperationException($"The signal to '{node}' was {sent.Outcome}.");
                    return;
                }
                if (attempt == 250) throw new InvalidOperationException($"'{node}' never waited.");
                await Task.Delay(20, stop);
            }
        }

        async Task StoppedAsync(int before)
        {
            for (var attempt = 0; partner.Stopped == before; attempt++)
            {
                if (attempt == 250) throw new InvalidOperationException("The cancelled job was not stopped.");
                await Task.Delay(20, stop);
            }
        }

        async Task<EfStore.RootImage> RunningAsync(Contract.ActorRef root)
        {
            for (var attempt = 0; ; attempt++)
            {
                if (await store.ReadFirstRootAsync(scope.Tenant, root.Id, stop) is { Status: InstanceStatus.Running } running) return running;
                if (attempt == 250) throw new InvalidOperationException("The waiting root did not commit.");
                await Task.Delay(20, stop);
            }
        }
    }

    private static Contract.StartSpec Start(string workflow) => WorkflowActor.WorkflowActor.Start(NativeExecutionModel.Start(workflow));

    private static int? Status(Contract.Reply reply) =>
        reply is { Error: null, Channel: "response", Item: JsonNode item } ? Values.To<HttpResponse>(item)?.StatusCode : null;

    private static string Describe(Contract.Reply reply) => $"channel {reply.Channel}, status {reply.Status}, error {reply.Error}";

    // The partner the jobs call: /ok answers at once, /slow after three seconds.
    private sealed class Partner : HttpMessageHandler
    {
        private readonly System.Collections.Concurrent.ConcurrentDictionary<string, int> calls = new(StringComparer.Ordinal);

        internal int Calls(string path) => calls.GetValueOrDefault(path);

        private int stopped;

        internal int Stopped => Volatile.Read(ref stopped);

        internal void Reset() => calls.Clear();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            calls.AddOrUpdate(path, 1, (_, count) => count + 1);
            if (path == "/slow") await Task.Delay(TimeSpan.FromSeconds(3), cancellationToken);
            if (path == "/stuck")
            {
                try { await Task.Delay(Timeout.Infinite, cancellationToken); }
                catch (OperationCanceledException) { Interlocked.Increment(ref stopped); throw; }
            }
            return path is "/ok" or "/slow"
                ? new(HttpStatusCode.OK) { Content = new StringContent("""{"ok":true}""", Encoding.UTF8, "application/json") }
                : new(HttpStatusCode.NotFound);
        }
    }

    private static void Require(bool condition, string description)
    {
        if (!condition) throw new InvalidOperationException(description);
        Console.WriteLine($"ok {description}");
    }
}
