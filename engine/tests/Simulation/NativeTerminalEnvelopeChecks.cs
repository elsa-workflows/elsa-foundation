using System.Globalization;
using System.Text.Json;
using Elsa.Workflows.Engine.Persistence.InMemory.Testing;
using Elsa.Workflows.Engine.Model;
using ActorCore = Elsa.Actors.Core;
using PublicRuntime = Elsa.Workflows.Engine.Model.WorkflowActors.WorkflowRuntime;
using PublicWorkflow = Elsa.Workflows.Engine.Model.WorkflowActors.WorkflowActor;
using static Elsa.Workflows.Engine.Testing.NativeTerminalFixture;
using WorkflowContributions = Elsa.Workflows.Engine.Actors.WorkflowContributions;

namespace Elsa.Workflows.Engine.Simulation;

internal static class NativeTerminalEnvelopeChecks
{
    private const int ReceiptGrowth = 24_500;
    private const int CreatorBatch = 500;

    internal static async Task Run(Action<bool, string> check)
    {
        foreach (var mode in new[] { Modes.Balanced, Modes.Durable })
        {
            await RunCase("TG-1(c1)", mode, Boundary.WithoutHandleCharge, thenDelete: false, check);
            await RunCase("TG-1(c2)", mode, Boundary.Exact, thenDelete: false, check);
            await RunCase("TG-2(3)", mode, Boundary.Exact, thenDelete: true, check);
            await RunCase("TG-1 cap+1", mode, Boundary.ExcessByte, thenDelete: false, check);
            await RunCase("TG-2 protected cap+1", mode, Boundary.ExcessByte, thenDelete: true, check);
        }
    }

    private enum Boundary { Exact, ExcessByte, WithoutHandleCharge }

    private static async Task RunCase(string scenario, string mode, Boundary boundary, bool thenDelete, Action<bool, string> check)
    {
        const long now = 1_702_310_000_000;
        var name = $"{scenario} {mode}";
        var oversize = boundary != Boundary.Exact;
        var store = new InMemoryStore(1, () => now);
        var scope = ContractScopes.Bind("native-terminal-envelope");
        var requests = new Requests(name);
        var ingress = new InMemoryIngress(store, requests, name + "successor", (_, kind) => kind is ActorCore.Kinds.Terminate or ActorCore.Kinds.Delete);
        var reads = new ActorList(store, 16);
        var runtime = new PublicRuntime(ingress, reads);
        var registry = new WorkflowRegistry()
            .Add(Wf.Workflow("detached", Wf.Set("done", "done", true)))
            .Add(Wf.Workflow("grandchild", TestWf.Delay("wait", 100_000)))
            .Add(Wf.Workflow("candidate", TestWf.Parallel("branches", null, Branches(mode))))
            .Add(Wf.Workflow("parent", TestWf.Dispatch("child", "candidate", wait: true, mode: mode)));
        var model = new ReceiptModel(new NativeExecutionModel(registry, new NativeOptions()), run => run.Workflow == "candidate", ReceiptGrowth);
        var actor = new PublicWorkflow([model]);
        var start = await runtime.StartAsync(scope, "start", NativeExecutionModel.Start("parent", mode));
        var parent = start.Actor ?? throw new InvalidOperationException("The Native parent was not admitted.");
        var parentId = store.FoundationTarget(scope.Tenant, parent.Id)!.Id;
        var candidateId = "";
        var creatorBatches = new List<string[]>();
        var candidateTurns = new List<TurnCommit>();
        var parentTerminates = new List<Message>();
        var wire = new CountingStore(store, () => { }, (batch, landed) =>
        {
            if (!landed) return;
            foreach (var turn in batch.Turns)
            {
                if (turn.Instance == parentId && turn.Row is { Children: { } children } && candidateId.Length == 0)
                    candidateId = ChildRegistry.Read(children).Single().Id;
                if (turn.Instance == parentId)
                    parentTerminates.AddRange(turn.Sent.Where(message => message.Kind == Kinds.Terminate && message.Target.Id == candidateId));
                if (turn.Instance != candidateId) continue;
                if (turn.Sent.Any(message => message.Kind is Kinds.Terminate or ActorCore.Kinds.ChildFinished))
                    candidateTurns.Add(turn);
                var creators = turn.Sent.Where(message => message.InboxScope == InboxKey.ChildCreatorScope &&
                    message.Start is { Parent: null }).Select(message => message.Id).ToArray();
                if (creators.Length != 0) creatorBatches.Add(creators);
            }
        });

        await using (var initial = await Own("original"))
        {
            await DriveUntil(initial, () => creatorBatches.Count >= 1 && Awaiting("batch-two"));
            await Publish("batch-two");
            await DriveUntil(initial, () => creatorBatches.Count >= 2 && Awaiting("batch-three"));
            await Publish("batch-three");
            await DriveUntil(initial, () => creatorBatches.Count >= 3 &&
                Row(candidateId) is { } row && ChildRegistry.Read(row.Children).SingleOrDefault() is { } child &&
                Row(child.Id) is { Status: InstanceStatus.Running });
        }
        var beforeRestore = Row(candidateId) ?? throw new InvalidOperationException("The authored candidate did not start.");
        var grandchild = ChildRegistry.Read(beforeRestore.Children).Single().Id;
        var reference = new ActorCore.ActorRef(store.FoundationReferenceOf(scope.Tenant, candidateId, beforeRestore.Creation)!);
        var initialState = State(beforeRestore);
        var detachedHandles = creatorBatches.SelectMany(batch => batch).ToArray();
        Report(creatorBatches.Select(batch => batch.Length).SequenceEqual([CreatorBatch, CreatorBatch, CreatorBatch]) &&
            detachedHandles.Distinct(StringComparer.Ordinal).Count() == CreatorBatch * 3 &&
            Handles(beforeRestore).Count == 1 && !Handles(beforeRestore).Intersect(detachedHandles).Any() &&
            initialState.Mode == mode && ReceiptModel.IsOpen(initialState),
            "three authored commits issue 1,500 distinct detached creators and leave the receipt open");

        // Import the old checkpoint shape with the real emitted IDs after the first owner fully stops.
        var oldHandles = DurableKeyJson.WriteKeys(Handles(beforeRestore).Concat(detachedHandles));
        store.Instances[candidateId] = beforeRestore with { CustomHandles = oldHandles };
        await using var successor = await Own("successor");

        if (thenDelete)
            Report(actor.ProtectsDeletion((await reads.GetAsync(scope, reference))!.Header, Row(candidateId)!.State, now),
                "the open receipt protects this workflow from deletion");

        var beforeGrowth = Row(candidateId)!;
        var state = State(beforeGrowth);
        // C1 projects the UTF-8 state, metadata, child reserve, maximum public header and the model's termination growth.
        var atLimit = checked((int)(Envelope - RowBytes(beforeGrowth, PublicHeaderReserve) - ReceiptGrowth));
        var padding = atLimit + (boundary switch
        {
            Boundary.WithoutHandleCharge => Bytes(oldHandles),
            Boundary.ExcessByte => 1,
            _ => 0
        });
        var growing = await ingress.SendAsync(scope, new ActorCore.Target.Ref(reference), "grow", ReceiptModel.Grow, padding.ToString(CultureInfo.InvariantCulture));
        await DriveUntil(successor, () => Row(candidateId)!.Revision > beforeGrowth.Revision);
        var afterGrowth = Row(candidateId)!;
        var growthView = await reads.GetAsync(scope, reference);
        Report(growing.Outcome == ActorCore.AdmissionOutcome.Accepted &&
            (oversize ? afterGrowth.State == beforeGrowth.State && growthView?.Park is not null &&
                    afterGrowth.Fault?.Contains("too large to store", StringComparison.Ordinal) == true
                : afterGrowth.Status == InstanceStatus.Running && afterGrowth.CustomHandles == oldHandles &&
                    RowBytes(afterGrowth, PublicHeaderReserve) + ReceiptGrowth == Envelope),
            oversize ? "the excess parks and preserves the previous checkpoint" : "the authored growth commits at the exact projected envelope");
        Console.WriteLine($"{name} state bytes {Bytes(afterGrowth.State)}, retained handle bytes {Bytes(oldHandles)}, terminal growth {ReceiptGrowth}");

        if (boundary == Boundary.ExcessByte) return;

        var target = thenDelete ? reference : parent;
        var view = await reads.GetAsync(scope, target) ?? throw new InvalidOperationException("The terminate target is missing.");
        var command = new ActorCore.OperatorCommand(view.Selection, ThenDelete: thenDelete, ExpectedTarget: thenDelete ? target : null);
        var deliveryTarget = new ActorCore.Target.Ref(target);
        var payload = JsonSerializer.Serialize(command);
        var reply = thenDelete ? ingress.RequestAsync(scope, deliveryTarget, "terminate", ActorCore.Kinds.Terminate, payload,
            null, new ActorCore.RequestOptions(null, now + 1_000)).AsTask() : null;
        var end = reply is null ? await ingress.SendAsync(scope, deliveryTarget, "terminate", ActorCore.Kinds.Terminate, payload) : null;
        await DriveUntil(successor, () => Row(grandchild)?.Status == InstanceStatus.Cancelled);
        var kept = reply is not null &&
            (await reply.WaitAsync(TimeSpan.FromSeconds(5))) is { Error: null, Item: "terminated and kept" };
        if (thenDelete)
            Report(kept, "the committed operator reply confirms the protected ThenDelete branch");

        var finished = Row(candidateId);
        var childRow = Row(grandchild);
        var cascading = candidateTurns.Where(turn => turn.Sent.Any(message => message.Kind == Kinds.Terminate)).ToArray();
        var noticeTurns = candidateTurns.SelectMany(turn => turn.Sent.Where(message => message.Kind == ActorCore.Kinds.ChildFinished)
            .Select(message => (Turn: turn, Message: message))).ToArray();
        var expectedStatus = oversize ? InstanceStatus.Faulted : InstanceStatus.Cancelled;
        var parentCreation = Row(parentId)!.Creation;
        Console.WriteLine($"{name} A {finished?.Status}/{finished?.Revision}, G {childRow?.Status}, " +
            $"cascade commits {cascading.Length}, parent notices {noticeTurns.Length}");
        Report((thenDelete ? kept : end?.Outcome == ActorCore.AdmissionOutcome.Accepted) &&
            finished is { Retired: false } && finished.Status == expectedStatus &&
            cascading is [var cascade] && cascade.Row is { } cascadeRow &&
            cascade.Expected == afterGrowth.Revision && cascadeRow.Status == expectedStatus &&
            cascade.Sent.Where(message => message.Kind == Kinds.Terminate).ToArray() is [var child] &&
            child.CascadeOrigin && child.Sender == candidateId && child.SenderCreation == finished.Creation &&
            child.Target.Id == grandchild && child.TargetCreation == childRow?.Creation &&
            childRow?.Status == InstanceStatus.Cancelled &&
            (thenDelete || parentTerminates is [var sent] && sent.CascadeOrigin && sent.SenderCreation == parentCreation &&
                sent.TargetCreation == finished.Creation && cascade.Consumed.Contains(sent.InboxKey)) &&
            noticeTurns is [{ Turn.Row.Revision: var noticeRevision, Message: var notice }] &&
            noticeRevision == (oversize ? afterGrowth.Revision : cascadeRow.Revision) &&
            notice.Sender == candidateId && notice.SenderCreation == finished.Creation &&
            notice.Target.Id == parentId && notice.TargetCreation == parentCreation &&
            notice.Read<FoundationChildNotice>() == new FoundationChildNotice(candidateId, expectedStatus, null, finished.Creation, !oversize),
            "the qualified cascade commits one bound terminate and the correct parent notice lands at its required boundary");

        if (oversize)
            Report(cascading is [{ Row: { } checkpoint }] && checkpoint.State == afterGrowth.State &&
                checkpoint.CustomHandles == oldHandles && finished?.State == afterGrowth.State && finished.CustomHandles == oldHandles,
                "the parked cascade preserves the saved faulted state and the predecessor handles");

        if (!oversize && finished is not null)
        {
            var terminalView = (await reads.GetAsync(scope, reference))!;
            var headerBytes = Bytes(terminalView.Header.TypeData)
                + terminalView.Header.Labels.Sum(pair => Bytes(pair.Key) + Bytes(pair.Value));
            var size = RowBytes(finished, headerBytes);
            Console.WriteLine($"{name} terminal envelope bytes {size}");
            Report(finished.CustomHandles == oldHandles && ReceiptModel.IsClosed(State(finished)) && size <= Envelope,
                "the terminal row keeps the predecessor handles, closes the receipt and fits");
        }

        InstanceRow? Row(string id) => store.Instances.GetValueOrDefault(id);
        bool Awaiting(string name) => Row(candidateId) is { } row && State(row).Waits.Values
            .Any(wait => wait.Kind == "event" && wait.Key == "event:" + name);
        void Report(bool condition, string description) => check(condition, $"{name}: {description}");
        async Task<IScopeActivation> Own(string suffix)
        {
            var node = name + suffix;
            var worker = new Worker(node, 0, wire, new ActorAdapter(store, actor, (requests, node),
                supported: WorkflowContributions.Supported, mappings: InMemoryWorkflowContributions.Supported),
                new WorkerOptions { Monotonic = () => 0, Transport = new Replies(requests) });
            return await new DurableHost([worker]).ActivateAsync(0) ?? throw new InvalidOperationException("The partition is already owned.");
        }
        async Task Publish(string id)
        {
            var result = await ingress.SendAsync(scope, new ActorCore.Target.Event("event:" + id), id, "published");
            if (result.Outcome != ActorCore.AdmissionOutcome.Accepted)
                throw new InvalidOperationException($"The Native gate '{id}' was not accepted.");
        }
    }

    private static async Task DriveUntil(IScopeActivation owner, Func<bool> finished)
    {
        await owner.WokenAsync(null);
        for (var pass = 0; pass < 48 && !finished(); pass++) await owner.RunAsync();
    }

    private static NativeState State(InstanceRow row) => JsonSerializer.Deserialize<NativeState>(row.State)!;
    private static IReadOnlyList<string> Handles(InstanceRow row) => row.CustomHandles is { } encoded ? DurableKeyJson.ReadKeys(encoded) : [];

    private static Node[] Branches(string mode) =>
    [
        TestWf.Node<Gate>("idle"),
        TestWf.Dispatch("attached", "grandchild", wait: true, mode: mode),
        TestWf.Sequence("old-creators", Spawn(1, mode), TestWf.Event("await-two", "batch-two"), Spawn(2, mode),
            TestWf.Event("await-three", "batch-three"), Spawn(3, mode)),
    ];

    private static Node Spawn(int batch, string mode) => TestWf.Node<DispatchBatch>($"spawns-{batch}",
        (nameof(DispatchBatch.Workflow), "detached"), (nameof(DispatchBatch.Count), CreatorBatch), (nameof(DispatchBatch.Mode), mode));

    private sealed class Replies(Requests requests) : IReplyTransport
    {
        public void Send(string node, Reply reply) => requests.Receive(reply);
    }
}
