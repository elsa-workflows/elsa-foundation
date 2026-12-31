using Elsa.Workflows.Engine.Persistence.InMemory.Testing;
using Elsa.Workflows.Engine.Model;
using ActorCore = Elsa.Actors.Core;
using Models = Elsa.Workflows.Engine.Core;
using PublicWorkflow = Elsa.Workflows.Engine.Model.WorkflowActors.WorkflowActor;
using PublicRuntime = Elsa.Workflows.Engine.Model.WorkflowActors.WorkflowRuntime;
using WorkflowContributions = Elsa.Workflows.Engine.Actors.WorkflowContributions;

namespace Elsa.Workflows.Engine.Simulation;

internal static class ContractNativeChecks
{
    public static async Task Run(Action<bool, string> check)
    {
        var direct = typeof(NativeExecutionModel).Assembly.GetReferencedAssemblies().Select(assembly => assembly.Name).ToArray();
        var graph = typeof(Elsa.Workflows.Runtime.Graph.Models.FlowchartConnection).Assembly.GetReferencedAssemblies().Select(assembly => assembly.Name);
        var foundationAssembly = typeof(ActorCore.ActorRef).Assembly.GetName().Name;
        var modelAssembly = typeof(Models.ITurn).Assembly.GetName().Name;
        check(direct.Contains(foundationAssembly) && direct.Contains(modelAssembly) &&
            direct.All(name => name == foundationAssembly || name == modelAssembly || name is "Elsa.Workflows.Runtime.Graph" or "Elsa.Workflows.Engine.Model.Activities" ||
                name?.StartsWith("System.", StringComparison.Ordinal) == true) &&
            graph.All(name => name?.StartsWith("System.", StringComparison.Ordinal) == true),
            "the compiled Native execution model uses the public contracts and its layer-three libraries");
        foreach (var mode in new[] { Modes.Balanced, Modes.Durable })
        {
            await Run((ok, label) => check(ok, $"{mode}: {label}"), mode);
        }
        await CompletedJobRestore(check);
        await NativeDetachedHandleChecks.Run(check);
        await DirectApprovalPreviewChecks.Run(check);
    }

    private static async Task Run(Action<bool, string> check, string mode)
    {
        const long initial = 1_701_800_000_000;
        const long due = initial + 100;
        var now = initial;
        var store = new InMemoryFixture(1, () => now);
        var scope = ContractScopes.Bind("acme");
        ActorCore.IIngress ingress = store.Ingress(new RequestLog("native-contract"), "native-contract");
        ActorCore.IActorReads reads = store.Reads(32);
        var runtime = new PublicRuntime(ingress, reads);
        var registry = new WorkflowRegistry()
            .Add(Wf.Workflow("nested", Wf.Set("nested-output", "output", "child value")))
            .Add(Wf.Workflow("main", TestWf.Sequence("sequence",
                TestWf.Delay("delay", 100),
                TestWf.Call("lookup", "pricing"),
                TestWf.Dispatch("child", "nested", wait: true),
                TestWf.Event("signal", "approval"),
                TestWf.Post("send", "https://partner.invalid/notify"))));
        var sent = new List<NativeOutbound>();
        var model = new PrototypeEffectModel(new NativeExecutionModel(registry, new NativeOptions()), sent.Add);
        var reference = (await runtime.StartAsync(scope, "start-native", NativeExecutionModel.Start("main", mode))).Actor!.Value;
        var target = new ActorCore.Target.Ref(reference);
        var owner = await Activate("native-first");
        await Pump(owner);

        var saved = State();
        var (wait, timer) = saved.Waits.Single(item => item.Value.Kind == "timer");
        var inputs = await runtime.InboxAsync(scope, reference);
        var restore = model.RestoreWaits(new(reference, scope.Tenant, model.Key, "main", null), saved);
        check(timer.Key.StartsWith('~') && timer.Due == due && inputs.Items is [{ Id: var id, Due: due }] && id == timer.Key &&
            restore.Timers is [{ Id: var restored, Kind: NativeKinds.Timer, Due: due, Payload: var payload }] &&
            restored == timer.Key && Json.Read<TimerFired>(payload!).Wait == wait,
            "Native commits the original timer recipe and the same opaque handle returned to the model");

        await ingress.SendAsync(scope, target, "forged-timer", NativeKinds.Timer, Json.Write(new TimerFired(wait)));
        await Pump(owner);
        check(State().Waits.ContainsKey(wait) && sent.Count == 0,
            "an outside timer-shaped message cannot release the Native wait");
        await ingress.SendAsync(scope, target, "malformed-timer", NativeKinds.Timer, "{");
        await Pump(owner);
        check(await reads.GetAsync(scope, reference) is { Header.Status: ActorCore.ActorStatus.Running, Park: null } &&
            State().Waits.ContainsKey(wait), "an unauthenticated malformed timer is ignored before decoding");
        await owner.DisposeAsync();

        now = due - 1;
        await using var successor = await Activate("native-next");
        await Pump(successor);
        check(State().Waits.ContainsKey(wait), "the Native timer remains dormant on the successor before its due reading");

        now = due;
        await Pump(successor);
        var after = State();
        check(after.Results.GetValueOrDefault("lookup")?.GetValue<string>() == "answer of pricing" &&
            after.Results.GetValueOrDefault("child")?["Output"]?.GetValue<string>() == "child value" &&
            after.Waits.Values.Any(item => item is { Kind: "event", Key: "event:approval" }),
            "the same Native engine runs the timed resume, background activity and exact child completion through the contract");

        await ingress.SendAsync(scope, new ActorCore.Target.Event("event:approval"), "approved", "published", "yes");
        await Pump(successor);
        var key = Models.EffectKey.For(reference.Id, "send", Models.EffectKey.RootPath, mode == Modes.Durable ? 1 : 0);
        check(await reads.GetAsync(scope, reference) is { Header.Status: ActorCore.ActorStatus.Finished } &&
            State().Results.GetValueOrDefault("signal")?["Payload"]?.GetValue<string>() == "yes" &&
            sent is [{ Actor: var sender, EffectKey: var effect, Effect: HttpSendEffect http }] &&
            sender == reference && effect == key && http.Request.Headers[SendHttpRequest.IdempotencyKeyHeader] == key,
            "Native finishes from the contract event and its HTTP activity derives the effect key from the opaque actor ref");

        async Task<SimulatedActivation> Activate(string node)
        {
            var worker = new SimulatedOwner(node, 0, store.Store, store.Bind(new PublicWorkflow([model]),
                supported: WorkflowContributions.Supported, mappings: InMemoryWorkflowContributions.Supported),
                new OwnerSettings { Monotonic = () => now - initial });
            return (await worker.ActivateAsync(0))!;
        }

        NativeState State() => Json.Read<NativeState>(store.Row(scope.Tenant, reference.Id).State);
    }

    internal static Task CheckRecoveryTimers(Action<bool, string> check) => NativeScenarios.Recovery.CheckRecoveryTimers(check);

    internal static Task CheckRecoveredSubscription(Action<bool, string> check) => NativeScenarios.Recovery.CheckRecoveredSubscription(check);

    private static async Task CompletedJobRestore(Action<bool, string> check)
    {
        const long now = 1_701_800_000_000;
        var store = new InMemoryFixture(1, () => now);
        var scope = ContractScopes.Bind("acme");
        ActorCore.IIngress ingress = store.Ingress(new RequestLog("native-job-restore"), "native-job-restore");
        ActorCore.IActorReads reads = store.Reads(16);
        var runtime = new PublicRuntime(ingress, reads);
        var model = new NativeExecutionModel(new WorkflowRegistry().Add(Wf.Workflow("job",
            TestWf.Parallel("parallel", null, TestWf.Call("lookup", "pricing"), Wf.Set("first", "a", 1),
                Wf.Set("second", "b", 2), TestWf.Event("wait", "signal")))), new NativeOptions());
        var reference = (await runtime.StartAsync(scope, "start", NativeExecutionModel.Start("job", Modes.Durable))).Actor!.Value;
        var instance = new Models.InstanceInfo(reference, scope.Tenant, model.Key, "job", null);
        var pendingWasRestorable = false;
        var queuedWasRestorable = false;
        var sawQueuedCompletion = false;
        var worker = new SimulatedOwner("native-job-restore", 0, store.Store, store.Bind(new PublicWorkflow([model]),
            supported: WorkflowContributions.Supported, mappings: InMemoryWorkflowContributions.Supported),
            new OwnerSettings { Monotonic = () => 0 });
        await using var owner = (await worker.ActivateAsync(0))!;
        for (var pass = 0; pass < 30; pass++)
        {
            await Pump(owner, 1);
            Observe();
        }
        var settled = store.Row(scope.Tenant, reference.Id);
        var applied = Json.Read<NativeState>(settled.State).Results.GetValueOrDefault("lookup")?.GetValue<string>();
        check(pendingWasRestorable && sawQueuedCompletion && !queuedWasRestorable && applied == "answer of pricing",
            $"a Durable job restores while pending and its committed agenda result cannot restart it " +
            $"(pending recipe {pendingWasRestorable}, queued result {sawQueuedCompletion}, queued recipe {queuedWasRestorable}, result {applied})");

        void Observe()
        {
            if (store.Row(scope.Tenant, reference.Id) is not { } row) return;
            var snapshot = Json.Read<NativeState>(row.State);
            var job = snapshot.Waits.SingleOrDefault(wait => wait.Value.Kind == "job").Key;
            if (job is null) return;
            var restored = model.RestoreWaits(instance, snapshot).Jobs.Any(recipe => recipe.Key == job);
            var hasTicket = row.Jobs is not null && DurableKeyJson.ReadKeys(row.Jobs).Contains(job);
            if (hasTicket) pendingWasRestorable |= restored;
            if (!hasTicket && snapshot.Agenda.Any(work => work is { Resume: true } && work.Wait == job))
            {
                sawQueuedCompletion = true;
                queuedWasRestorable |= restored;
            }
        }
    }

    private static async Task Pump(SimulatedActivation owner, int passes = 25)
    {
        for (var step = 0; step < passes; step++)
        {
            await owner.WokenAsync(null);
            await owner.RunAsync();
            await Task.Yield();
        }
    }
}
