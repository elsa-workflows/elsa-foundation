using Elsa.Workflows.Engine.Persistence.InMemory.Testing;
using Elsa.Workflows.Engine.Model;
using Elsa.Workflows.Engine.Model.Checks;
using ActorCore = Elsa.Actors.Core;
using WorkflowActorType = Elsa.Workflows.Engine.Model.WorkflowActors.WorkflowActor;
using WorkflowContributions = Elsa.Workflows.Engine.Actors.WorkflowContributions;

namespace Elsa.Workflows.Engine.Simulation;

internal static class DirectApprovalPreviewChecks
{
    internal static async Task Run(Action<bool, string> check)
    {
        const long now = 1_792_000_000_000;
        var store = new InMemoryStore(1, () => now);
        var writes = new List<TurnCommit>();
        var wire = new CountingStore(store, () => { }, (batch, landed) =>
        {
            if (landed) writes.AddRange(batch.Turns.Where(turn => turn.Row is not null));
        });
        var scope = ContractScopes.Bind("preview");
        var ingress = new InMemoryIngress(store, new Requests("direct-preview"), "direct-preview");
        var reads = new ActorList(store, 32);
        var runtime = new Elsa.Workflows.Engine.Model.WorkflowActors.WorkflowRuntime(ingress, reads);
        await using var first = await Activate("first");
        var admitted = await runtime.StartAsync(scope, "birth", NativeExecutionModel.Start(DirectApprovalWorkflow.Definition));
        var reference = admitted.Actor!.Value;
        await Pump(first);
        var journal = await reads.TailAsync(scope, reference);
        check(writes.Count == 1 && writes[0] is { Expected: null, Row.Revision: 1, Row.StateVersion: 1, Row.Status: InstanceStatus.Running } &&
            writes[0].Consumed.Count == 1 && writes[0].Header?.TypeData.Contains("\"Version\":1,", StringComparison.Ordinal) == true &&
            writes[0].Header?.Labels.GetValueOrDefault("definition") == DirectApprovalWorkflow.Definition,
            "public Native start consumes its exact creator and commits the open frame, workflow header and journal");
        check(journal.Items.All(entry => entry.Revision == 1) && store.Subscriptions.Count == 2, "the start registers one wait for each approval");

        var firstApproval = await Send("approval-1", DirectApprovalWorkflow.First, "Ada");
        await Pump(first);
        var afterFirst = await reads.GetAsync(scope, reference);
        check(firstApproval.Outcome == ActorCore.AdmissionOutcome.Accepted && firstApproval.Actor == reference &&
            afterFirst?.Header.Status == ActorCore.ActorStatus.Running &&
            writes.Count == 2 && writes[1] is { Expected: 1, Row.Revision: 2 } && writes[1].Done.Count == 1 &&
            DirectApprovalWorkflow.Approvals(State()).SequenceEqual(["Ada"]),
            "first approval stores one value and marks the retained exact input done at revision two");
        var before = (await reads.TailAsync(scope, reference)).Items.ToArray();
        await first.DisposeAsync();

        await using var next = await Activate("successor");
        ingress = new InMemoryIngress(store, new Requests("direct-preview-successor"), "direct-preview-successor");
        var duplicate = await Send("approval-1", DirectApprovalWorkflow.First, "replacement");
        await Pump(next);
        check(duplicate.Outcome == ActorCore.AdmissionOutcome.Duplicate && duplicate.Actor == reference && writes.Count == 2 &&
            (await reads.TailAsync(scope, reference)).Items.SequenceEqual(before) &&
            DirectApprovalWorkflow.Approvals(State()).SequenceEqual(["Ada"]),
            "a cold owner ignores replay of the original operation and preserves its first value and journal");

        var secondApproval = await Send("approval-2", DirectApprovalWorkflow.Second, "Grace");
        await Pump(next);
        var ended = await reads.GetAsync(scope, reference);
        var result = DirectApprovalWorkflow.Approvals(State());
        check(secondApproval.Outcome == ActorCore.AdmissionOutcome.Accepted && secondApproval.Actor == reference &&
            ended?.Header is { Status: ActorCore.ActorStatus.Finished, EndedAt: now } &&
            result.SequenceEqual(["Ada", "Grace"]) && writes.Count == 3 && writes[2] is { Expected: 2, Row.Revision: 3, Unsubscribe: true } &&
            writes[2].Done.Count == 1, "second approval finishes once, marks its retained input done and records its terminal timestamp");
        check(writes.All(t => t.Sent.Count == 0 && t.Held is null or { Count: 0 } &&
            t.FoundationCascade is null) && store.Subscriptions.Count == 0,
            "the three authored turns emit no timers, jobs, child starts, broadcasts or held inputs, and the end leaves no wait");
        var terminalJournal = await reads.TailAsync(scope, reference);
        var history = terminalJournal.Items.Select(entry => Json.Read<string>(entry.Entry)).ToList();
        check(history.Count(entry => DirectApprovalWorkflow.ApprovalOf(entry) == DirectApprovalWorkflow.First) == 1 && history.Count(entry => DirectApprovalWorkflow.ApprovalOf(entry) == DirectApprovalWorkflow.Second) == 1 &&
            history.Last() == "end" && history.Count(entry => entry == "end") == 1 && writes[2].Journal is not null, "the public journal records each accepted approval and one ending");

        NativeState State() => Json.Read<NativeState>(store.ReadFoundationActor(scope.Tenant, reference.Id).Actor!.Row.State);

        ValueTask<ActorCore.Admission> Send(string operation, string approval, string value) => ingress.SendAsync(scope, new ActorCore.Target.Ref(reference),
            operation, NativeKinds.Resume, Gate.Open(approval, value));

        async Task<IScopeActivation> Activate(string node)
        {
            var registry = new WorkflowRegistry().Add(DirectApprovalWorkflow.Build());
            var actor = new WorkflowActorType([new NativeExecutionModel(registry, new NativeOptions())]);
            var worker = new Worker(node, 0, wire, new ActorAdapter(store, actor,
                supported: WorkflowContributions.Supported, mappings: InMemoryWorkflowContributions.Supported), new WorkerOptions { Monotonic = () => 0 });
            return (await new DurableHost([worker]).ActivateAsync(0))!;
        }

        static async Task Pump(IScopeActivation activation)
        {
            for (var pass = 0; pass < 10; pass++)
            {
                await activation.WokenAsync(null);
                await activation.RunAsync();
            }
        }
    }
}
