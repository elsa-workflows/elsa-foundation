using Kernel.Foundation.InMemory;
using Kernel.Native;
using System.Text.Json;
using System.Text.Json.Nodes;
using Contract = Kernel.Foundation.Contracts;
using PublicWorkflow = Kernel.WorkflowActor.WorkflowActor;
using PublicRuntime = Kernel.WorkflowActor.WorkflowRuntime;

namespace Elsa.Workflows.Runtime.Native.Migration;

internal static class StructuredMigrationChecks
{
    internal static async Task RunAsync(Action<bool, string> check)
    {
        foreach (var mode in new[] { Modes.Balanced, Modes.Durable })
        {
            void Check(bool ok, string message) => check(ok, $"{mode}: {message}");
            await CheckSequence(mode, Check);
            await CheckContainers(mode, Check);
            await CheckLoopAndGraph(mode, Check);
            await CheckStoredReferences(mode, Check);
            await CheckLiteralLookup(mode, Check);
            await CheckLiteralNumber(mode, Check);
            await CheckClonedLiteral(mode, Check);
            await CheckFinished(mode, Check);
            var job = Wf.Workflow("pending-job", TestWf.Call("service", "migration"));
            await using var withJob = await WaitingActor.StartAsync(job, mode, singleTurn: true);
            var checkpoint = Json.Read<NativeState>(withJob.Checkpoint());
            var wait = checkpoint.Waits.Values.Single();
            Check(wait.Kind == "job" && checkpoint.Frames[wait.Frame].Node == "service" && withJob.HasPendingJob(wait.Key),
                "the stored background wait has its exact pending ticket");
            Check(StructuredMigration.Validate(job, job, checkpoint) == StructuredMigrationFinding.UnsupportedCheckpoint,
                "an outstanding background job refuses migration even to the same definition");
        }
        await CheckQueuedWork(check);
        await CheckScopedOutputContract(check);
    }

    private static async Task CheckScopedOutputContract(Action<bool, string> check)
    {
        var original = new GraphOutputAssignment("Double", "Single");
        var changed = original with { TypeAlias = "Decimal" };
        var source = GraphWithOutput(original);
        var target = GraphWithOutput(changed);
        var legacy = GraphWithOutput(null);
        var oldDescription = NativeRecoveryMaterial.Describe(legacy)["nodes"]!.AsArray()[1]!.AsObject();
        var sourceDescription = NativeRecoveryMaterial.Describe(source)["nodes"]!.AsArray()[1]!.AsObject();
        var targetDescription = NativeRecoveryMaterial.Describe(target)["nodes"]!.AsArray()[1]!.AsObject();
        check(oldDescription["Id"]!.GetValue<string>() == "output" && !oldDescription.ContainsKey("OutputAssignment"),
            "a legacy output has no assignment metadata in recovery material");
        check(sourceDescription["OutputAssignment"] is not null && !JsonNode.DeepEquals(sourceDescription, targetDescription),
            "a changed scoped output contract changes its exact recovery material");

        await using var actor = await WaitingActor.StartAsync(source, Modes.Durable, singleTurn: true);
        var state = Json.Read<NativeState>(actor.Checkpoint());
        check(state.Agenda.Any(work => work.Node == "output"), "the scoped output is queued at the migration checkpoint");
        check(StructuredMigration.Validate(source, source, state) == StructuredMigrationFinding.UnsupportedCheckpoint,
            "an unchanged scoped Graph still requires its own migration support");
        check(StructuredMigration.Validate(source, target, state) == StructuredMigrationFinding.AuthoredNode,
            "migration detects a different assignment contract on a live scoped output");

        static Workflow GraphWithOutput(GraphOutputAssignment? assignment)
        {
            var output = Wf.SetOutput("output", "total", 1);
            output.OutputAssignment = assignment;
            return Wf.Workflow("scoped-output", Wf.GraphActivity("graph",
                new GraphBoundary { Outputs = [new GraphOutput("total")] }, output));
        }
    }

    private static async Task CheckLoopAndGraph(string mode, Action<bool, string> check)
    {
        var loop = Wf.Workflow("loop-source", TestWf.ForEach("loop", Binding.Literal(new[] { 1, 2 }), Wait()));
        await using (var actor = await WaitingActor.StartAsync(loop, mode))
        {
            var state = Json.Read<NativeState>(actor.Checkpoint());
            check(state.Waits.Values.Single().Key == "event:ready" &&
                StructuredMigration.Validate(loop, Wf.Workflow("loop-same",
                    TestWf.ForEach("loop", Binding.Literal(new[] { 1, 2 }), Wait())), state) is null,
                "ForEach can keep its current iteration and unchanged body slot");
            check(StructuredMigration.Validate(loop, Wf.Workflow("loop-change-items",
                TestWf.ForEach("loop", Binding.Literal(new[] { 2, 1 }), Wait())), state) == StructuredMigrationFinding.AuthoredNode,
                "ForEach rejects a changed ordered items binding");
            check(StructuredMigration.Validate(loop, Wf.Workflow("loop-change-body",
                TestWf.ForEach("loop", Binding.Literal(new[] { 1, 2 }), TestWf.Event("replacement", "ready"))), state)
                == StructuredMigrationFinding.LiveNode, "ForEach refuses a replacement for the live body ID");
        }

        var graph = Wf.Workflow("graph", TestWf.Flowchart("flowchart", [Wait()], []));
        await using (var actor = await WaitingActor.StartAsync(graph, mode))
        {
            var state = Json.Read<NativeState>(actor.Checkpoint());
            check(state.Waits.Values.Single().Key == "event:ready" &&
                StructuredMigration.Validate(graph, graph, state) == StructuredMigrationFinding.UnsupportedCheckpoint,
                "a live Flowchart requires its own token-state validator");
        }

        var whileLoop = Wf.Workflow("while-source", TestWf.While("while", true, Wait()));
        await using (var actor = await WaitingActor.StartAsync(whileLoop, mode))
        {
            var state = Json.Read<NativeState>(actor.Checkpoint());
            check(state.Waits.Values.Single().Key == "event:ready" &&
                StructuredMigration.Validate(whileLoop, Wf.Workflow("while-same", TestWf.While("while", true, Wait())), state) is null,
                "While can keep its body and current iteration");
            check(StructuredMigration.Validate(whileLoop, Wf.Workflow("while-different",
                TestWf.While("while", true, TestWf.Event("other", "ready"))), state) == StructuredMigrationFinding.LiveNode,
                "While cannot replace a live body");
            // Spec 1232: the UndefinedAsNull policy decides what the loop's later expressions yield.
            var otherPolicy = new Workflow("while-policy", TestWf.While("while", true, Wait())) { UndefinedAsNull = true };
            check(StructuredMigration.Validate(whileLoop, otherPolicy, state) == StructuredMigrationFinding.ValuePolicy &&
                StructuredMigration.Validate(otherPolicy, new Workflow("while-policy-same", TestWf.While("while", true, Wait())) { UndefinedAsNull = true }, state) is null,
                "a version with another UndefinedAsNull policy is refused, and one with the same policy is not");
            // The policy is part of what a suspended activity recovers against, and a workflow without it describes as before.
            check(NativeRecoveryMaterial.Describe(whileLoop)["undefinedAsNull"] is null &&
                NativeRecoveryMaterial.Describe(otherPolicy)["undefinedAsNull"]?.GetValue<bool>() == true &&
                Wf.VersionOf("definition", otherPolicy).UndefinedAsNull && !Wf.VersionOf("definition", whileLoop).UndefinedAsNull,
                "the recovery material names the UndefinedAsNull policy only when it is on, and a version of a workflow keeps it");
            // Spec 1222 FR-008: what a live node's expression may read by a computed name is part of its binding.
            Workflow Reading(string id, params HostVariableRead[]? reads) => Wf.Workflow(id,
                TestWf.While("while", new HostExpressionBinding("JavaScript", "variables[args.key]", [], "Boolean") { VariableReads = reads }, Wait()));
            check(StructuredMigration.Validate(Reading("reads", new HostVariableRead("count", "count")), Reading("reads-same", new HostVariableRead("count", "count")), state) is null &&
                StructuredMigration.Validate(Reading("reads", new HostVariableRead("count", "count")), Reading("reads-other", new HostVariableRead("count", "total")), state) == StructuredMigrationFinding.AuthoredNode &&
                StructuredMigration.Validate(Reading("reads", null), Reading("reads-marked"), state) == StructuredMigrationFinding.AuthoredNode,
                "a live node keeps a host expression whose computed variable reads are the same, and no other");
            // Why a read is refused is host wording: rewording it leaves a suspended run recoverable. Refusing a read that was served does not.
            check(StructuredMigration.Validate(Reading("reads", new HostVariableRead("count", null, "old wording")), Reading("reads-reworded", new HostVariableRead("count", null, "new wording")), state) is null &&
                StructuredMigration.Validate(Reading("reads", new HostVariableRead("count", "count")), Reading("reads-refused", new HostVariableRead("count", null, "refused")), state) == StructuredMigrationFinding.AuthoredNode,
                "a refused read compares by its name alone, and a read that turns refused is a change");
        }
    }

    private static async Task CheckSequence(string mode, Action<bool, string> check)
    {
        var source = Definition("source", Prefix(), Wait(), Wf.Set("tail", "output", "source"));
        await using var actor = await WaitingActor.StartAsync(source, mode);
        var before = actor.Checkpoint();
        var state = Json.Read<NativeState>(before);
        check(state.Frames.Values.Any(frame => frame.Node == "wait") && state.Waits.Values.Single().Key == "event:ready" &&
            state.Variables["output"]?.GetValue<string>() == "prefix", "the public Native turn commits the prefix and active wait");

        Check(Definition("target", Prefix(), Wait(), Wf.Set("new-tail", "output", "target")), null,
            "a Sequence can replace its unstarted tail");
        Check(Definition("insert-prefix", Prefix(), Wf.Set("extra", "output", "extra"), Wait()),
            StructuredMigrationFinding.SequencePrefix, "a new child inserted ahead of the waiting child is refused");
        Check(Definition("move-prefix", Wait(), Prefix()), StructuredMigrationFinding.SequencePrefix,
            "a completed child cannot move behind the waiting child");
        Check(Definition("change-wait", Prefix(), TestWf.Event("wait", "other")), StructuredMigrationFinding.AuthoredNode,
            "a changed literal on the live wait is refused");
        Check(Definition("different-binding", Prefix(), TestWf.Event("wait", Binding.Var("output"))),
            StructuredMigrationFinding.AuthoredNode, "a different binding kind on the live wait is refused");
        Check(Definition("move-wait", Prefix(), TestWf.Sequence("inner", Wait())),
            StructuredMigrationFinding.LiveParent, "the live wait must keep its parent");
        Check(Wf.Workflow("add-declaration", TestWf.Sequence("sequence", Prefix(), Wait()), ("output", null), ("new", 1)),
            StructuredMigrationFinding.VariableDeclarations, "declared defaults are not mapped by this validation slice");
        Check(new Workflow("move-storage", TestWf.Sequence("sequence", Prefix(), Wait()), new Dictionary<string, JsonNode?> { ["output"] = null })
                { VariableStorage = new Dictionary<string, NativeValueStorage> { ["output"] = NativeValueStorage.In("blob") } },
            StructuredMigrationFinding.VariableDeclarations, "a value cannot move to a driver that never stored it");
        check(actor.Checkpoint() == before && Json.Write(state) == Json.Write(Json.Read<NativeState>(before)),
            "validating multiple candidates leaves both the loaded and persisted checkpoint intact");

        await actor.PublishAsync();
        check(actor.Status() == InstanceStatus.Finished && Json.Read<NativeState>(actor.Checkpoint()).Variables["output"]?.GetValue<string>() == "source",
            "the unchanged live instance consumes its original wait and executes the source tail");
        void Check(Workflow target, StructuredMigrationFinding? expected, string label) =>
            check(StructuredMigration.Validate(source, target, state) == expected, label);
    }

    private static async Task CheckContainers(string mode, Action<bool, string> check)
    {
        var condition = Wf.Workflow("if-source", TestWf.If("if", true, Wait(), Wf.Set("else", "output", 1)));
        await using (var actor = await WaitingActor.StartAsync(condition, mode))
        {
            var state = Json.Read<NativeState>(actor.Checkpoint());
            check(state.Frames.Values.Any(frame => frame.Node == "wait" && frame.Tag == "True"),
                "the If checkpoint identifies the selected branch");
            check(StructuredMigration.Validate(condition, Wf.Workflow("if-safe",
                TestWf.If("if", true, Wait(), Wf.Set("changed-else", "output", 2))), state) is null,
                "the untaken If branch can change");
            check(StructuredMigration.Validate(condition, Wf.Workflow("if-unsafe",
                TestWf.If("if", true, Wf.Set("added-then", "output", 2), Wait())), state) == StructuredMigrationFinding.AuthoredNode,
                "an active branch cannot switch slots");
        }

        var parallel = Wf.Workflow("parallel-source", TestWf.Parallel("parallel", 2, Wait(), TestWf.Event("second", "other")));
        await using (var actor = await WaitingActor.StartAsync(parallel, mode))
        {
            var state = Json.Read<NativeState>(actor.Checkpoint());
            check(state.Waits.Count == 2, "both Parallel branches have live waits");
            check(StructuredMigration.Validate(parallel, Wf.Workflow("parallel-safe",
                TestWf.Parallel("parallel", 2, TestWf.Event("second", "other"), Wait())), state) is null,
                "Parallel accepts the same branch IDs in a different order");
            check(StructuredMigration.Validate(parallel, Wf.Workflow("parallel-add",
                TestWf.Parallel("parallel", 2, Wait(), TestWf.Event("second", "other"), TestWf.Event("third", "another"))), state)
                == StructuredMigrationFinding.ChildLayout, "a live Parallel cannot add a branch");
        }
    }

    private static async Task CheckStoredReferences(string mode, Action<bool, string> check)
    {
        var source = Definition("result-source", TestWf.Event("first", "prelude"), Wait());
        await using (var actor = await WaitingActor.StartAsync(source, mode))
        {
            await actor.PublishAsync("prelude");
            var state = Json.Read<NativeState>(actor.Checkpoint());
            check(state.Results.ContainsKey("first") && state.Frames.Values.All(frame => frame.Node != "first"),
                "an event result keeps its source node after that frame is gone");
            check(StructuredMigration.Validate(source, Definition("result-change", TestWf.Event("first", "changed"), Wait()), state)
                == StructuredMigrationFinding.AuthoredNode, "a saved result keeps the completed node's bindings live");
        }

        Workflow Loop(string first) => Definition("loop-result",
            TestWf.ForEach("loop", Binding.Literal(new[] { 1 }), TestWf.Sequence("body", TestWf.Event("first", first), Wait())));
        await using (var actor = await WaitingActor.StartAsync(Loop("prelude"), mode))
        {
            await actor.PublishAsync("prelude");
            var state = Json.Read<NativeState>(actor.Checkpoint());
            check(state.Results.Count == 0 && state.Frames.Values.Single(frame => frame.Node == "body").Results!.ContainsKey("first"),
                "a result in a loop pass is stored with that pass");
            check(StructuredMigration.Validate(Loop("prelude"), Loop("changed"), state) == StructuredMigrationFinding.AuthoredNode,
                "a result saved in an open loop pass keeps the completed node's bindings live");
        }

        var trigger = Definition("trigger-source", Wait(), TestWf.Event("future-trigger", "future"));
        await using (var actor = await WaitingActor.StartAsync(trigger, mode, trigger: "future-trigger"))
        {
            var state = Json.Read<NativeState>(actor.Checkpoint());
            check(state.TriggerNode == "future-trigger" && state.Frames.Values.All(frame => frame.Node != "future-trigger"),
                "the pending trigger points to a node with no frame");
            check(StructuredMigration.Validate(trigger, Definition("remove-trigger", Wait()), state)
                == StructuredMigrationFinding.LiveNode, "the queued trigger's target cannot be removed");
        }
    }

    private static async Task CheckQueuedWork(Action<bool, string> check)
    {
        var source = Definition("agenda-source", Wait(), Wf.Set("tail", "output", 1));
        await using var actor = await WaitingActor.StartAsync(source, Modes.Durable, singleTurn: true);
        var state = Json.Read<NativeState>(actor.Checkpoint());
        check(state.Agenda.Any(work => work.Node == "wait") && state.Frames.Values.All(frame => frame.Node != "wait"),
            "Durable persists a scheduled child before its frame starts");
        check(StructuredMigration.Validate(source, Definition("remove-queued", Wf.Set("tail", "output", 1)), state)
            == StructuredMigrationFinding.LiveNode, "a scheduled child remains live even without a frame");

        // Every installed activity is a RegisteredLeaf node, so a live one may migrate only onto the same installed activity.
        static Node Hosted(string activity) => new("hosted", typeof(RegisteredLeaf)) { Hosted = new HostedActivityRef(activity) };
        var hosted = Definition("hosted-source", Hosted("Acme.Activities.Notify"), Wf.Set("tail", "output", 1));
        await using (var queued = await WaitingActor.StartAsync(hosted, Modes.Durable, singleTurn: true))
        {
            var hostedState = Json.Read<NativeState>(queued.Checkpoint());
            check(hostedState.Agenda.Any(work => work.Node == "hosted") &&
                StructuredMigration.Validate(hosted, Definition("hosted-same", Hosted("Acme.Activities.Notify"), Wf.Set("tail", "output", 1)), hostedState) is null,
                "a scheduled installed activity keeps its node onto the same installed activity");
            check(StructuredMigration.Validate(hosted, Definition("hosted-other", Hosted("Acme.Activities.Escalate"), Wf.Set("tail", "output", 1)), hostedState)
                == StructuredMigrationFinding.LiveNode, "a scheduled installed activity refuses another installed activity at its node");
        }

        var nested = TestWf.Sequence("nested", Wait());
        await CheckUnstarted(nested, TestWf.Sequence("nested", Wait(), Prefix()),
            "a scheduled Sequence can append to its unstarted children");
        var branch = TestWf.If("nested", true, Wait(), Prefix());
        await CheckUnstarted(branch, TestWf.If("nested", true, TestWf.Event("new-then", "first"), TestWf.Event("new-else", "second")),
            "a scheduled If can change either branch before choosing one");

        async Task CheckUnstarted(Node scheduled, Node changed, string message)
        {
            var workflow = Definition("scheduled-container", scheduled);
            await using var pending = await WaitingActor.StartAsync(workflow, Modes.Durable, singleTurn: true);
            var checkpoint = Json.Read<NativeState>(pending.Checkpoint());
            var queued = checkpoint.Agenda.Single();
            check(!queued.Resume && queued.Node == scheduled.Id && queued.Parent is { } parent &&
                checkpoint.Frames[parent].Node == "sequence" && !checkpoint.Frames.ContainsKey(queued.Frame),
                $"{scheduled.Type.Name} has a pending start in its parent and no frame yet");
            check(StructuredMigration.Validate(workflow, Definition("child-list", changed), checkpoint) is null, message);
            check(StructuredMigration.Validate(workflow, Definition("parent-prefix", Wf.Set("inserted", "output", 1), changed), checkpoint)
                == StructuredMigrationFinding.SequencePrefix, "the running parent still protects the scheduled child's position");
        }
    }

    private static async Task CheckLiteralLookup(string mode, Action<bool, string> check)
    {
        foreach (var ignoreCase in new[] { false, true })
        {
            var source = WithLookup(ignoreCase);
            await using var actor = await WaitingActor.StartAsync(source, mode);
            var state = Json.Read<NativeState>(actor.Checkpoint());
            check(state.Waits.Values.Single().Key == "event:ready" &&
                StructuredMigration.Validate(source, WithLookup(ignoreCase), state) is null,
                $"a waiting custom leaf keeps its nested JSON lookup setting ({ignoreCase})");
            check(StructuredMigration.Validate(source, WithLookup(!ignoreCase), state) == StructuredMigrationFinding.AuthoredNode,
                "identical JSON text cannot change case lookup in a waiting leaf's nested object");
            await actor.PublishAsync();
            check(actor.Status() == InstanceStatus.Finished &&
                Json.Read<NativeState>(actor.Checkpoint()).Results["lookup"]?.GetValue<bool>() == ignoreCase,
                $"the resumed leaf observes its authored nested JSON lookup setting ({ignoreCase})");
        }

        static Workflow WithLookup(bool ignoreCase)
        {
            var value = new JsonArray(new JsonObject(new JsonNodeOptions { PropertyNameCaseInsensitive = ignoreCase })
                { ["Name"] = "present" });
            return Wf.Workflow("literal-lookup",
                Wf.Node<LookupOnResume>("lookup", (nameof(LookupOnResume.Settings), Binding.Literal(value))));
        }
    }

    private static async Task CheckLiteralNumber(string mode, Action<bool, string> check)
    {
        foreach (var (name, create, readsInt32) in new (string, Func<JsonNode>, bool)[]
        {
            ("Int32", () => JsonValue.Create(1)!, true),
            ("Int64", () => JsonValue.Create(1L)!, false),
            ("parsed JSON", () => JsonNode.Parse("1")!, true),
        })
        {
            var source = WithNumber(create());
            await using var actor = await WaitingActor.StartAsync(source, mode);
            var checkpoint = Json.Read<NativeState>(actor.Checkpoint());
            check(checkpoint.Waits.Values.Single().Key == "event:ready" &&
                StructuredMigration.Validate(source, WithNumber(create()), checkpoint) is null,
                $"an independently constructed equal {name} scalar stays compatible");
            var changed = WithNumber(name == "Int32" ? JsonValue.Create(1L)! : JsonValue.Create(1)!);
            check(StructuredMigration.Validate(source, changed, checkpoint) == StructuredMigrationFinding.AuthoredNode,
                $"the {name} scalar keeps its typed representation even when JSON text is identical");
            await actor.PublishAsync();
            check(actor.Status() == InstanceStatus.Finished &&
                Json.Read<NativeState>(actor.Checkpoint()).Results["number"]?.GetValue<bool>() == readsInt32,
                $"the resumed leaf reads the {name} scalar as Int32: {readsInt32}");
        }

        static Workflow WithNumber(JsonNode number) => Wf.Workflow("literal-number",
            Wf.Node<ReadNumberOnResume>("number", (nameof(ReadNumberOnResume.Number), Binding.Literal(number))));
    }

    private static async Task CheckClonedLiteral(string mode, Action<bool, string> check)
    {
        const string plain = "\"a\"", escaped = "\"\\u0061\"";
        var caseSensitive = new JsonNodeOptions { PropertyNameCaseInsensitive = false };
        var ignoreCase = new JsonNodeOptions { PropertyNameCaseInsensitive = true };
        foreach (var (name, arrayOptions, objectOptions, scalarOptions, raw, expected) in new[]
        {
            ("default", (JsonNodeOptions?)null, (JsonNodeOptions?)null, (JsonNodeOptions?)null, plain, "unset/unset/unset"),
            ("explicit array", caseSensitive, null, null, plain, "False/False/False"),
            ("case-insensitive array", ignoreCase, null, null, plain, "True/True/True"),
            ("explicit child object", null, caseSensitive, null, plain, "unset/False/False"),
            ("explicit child scalar", null, null, caseSensitive, plain, "unset/unset/False"),
            ("escaped token", null, null, null, escaped, "unset/unset/unset"),
        })
        {
            var source = WithLiteral(arrayOptions, objectOptions, scalarOptions, raw);
            await using var actor = await WaitingActor.StartAsync(source, mode);
            var checkpoint = Json.Read<NativeState>(actor.Checkpoint());
            var same = WithLiteral(arrayOptions, objectOptions, scalarOptions, raw);
            var changed = name == "default" ? WithLiteral(caseSensitive, null, null, plain) : WithLiteral(null, null, null, plain);
            check(StructuredMigration.Validate(source, same, checkpoint) is null &&
                StructuredMigration.Validate(source, changed, checkpoint) == StructuredMigrationFinding.AuthoredNode,
                $"the waiting leaf preserves distinct cloned JSON metadata and accepts equivalent clones ({name})");
            await actor.PublishAsync();
            check(actor.Status() == InstanceStatus.Finished &&
                Json.Read<NativeState>(actor.Checkpoint()).Results["inspect"]?.GetValue<string>() == expected + "/" + raw,
                $"the resumed leaf observes the cloned lookup options and raw scalar spelling ({name})");
        }

        static Workflow WithLiteral(JsonNodeOptions? arrayOptions, JsonNodeOptions? objectOptions,
            JsonNodeOptions? scalarOptions, string raw)
        {
            var child = new JsonObject(objectOptions) { ["value"] = JsonValue.Create(1, scalarOptions) };
            var input = new JsonArray(arrayOptions) { child, JsonNode.Parse(raw) };
            return Wf.Workflow("cloned-literal", Wf.Node<InspectClonedLiteral>("inspect",
                (nameof(InspectClonedLiteral.Input), Binding.Literal(input))));
        }
    }

    public sealed class InspectClonedLiteral : StatefulActivity<string, int, JsonNode?>
    {
        [Input] public JsonArray Input { get; set; } = [];
        protected override ValueTask<Transition> ExecuteAsync(StartContext<JsonNode?> context) =>
            new(Suspend(0, TestWf.EventWait("ready")));
        protected override ValueTask<Transition> ResumeAsync(ResumeContext<int, JsonNode?> context)
        {
            static string Lookup(JsonNode node) => node.Options?.PropertyNameCaseInsensitive.ToString() ?? "unset";
            return new(Complete($"{Lookup(Input)}/{Lookup(Input[0]!)}/{Lookup(Input[0]!["value"]!)}/{Input[1]!.GetValue<JsonElement>().GetRawText()}"));
        }
    }

    public sealed class ReadNumberOnResume : StatefulActivity<bool, int, JsonNode?>
    {
        [Input] public JsonValue Number { get; set; } = null!;
        protected override ValueTask<Transition> ExecuteAsync(StartContext<JsonNode?> context) =>
            new(Suspend(0, TestWf.EventWait("ready")));
        protected override ValueTask<Transition> ResumeAsync(ResumeContext<int, JsonNode?> context) =>
            new(Complete(Number.TryGetValue<int>(out var value) && value == 1));
    }

    public sealed class LookupOnResume : StatefulActivity<bool, int, JsonNode?>
    {
        [Input] public JsonArray Settings { get; set; } = [];
        protected override ValueTask<Transition> ExecuteAsync(StartContext<JsonNode?> context) =>
            new(Suspend(0, TestWf.EventWait("ready")));
        protected override ValueTask<Transition> ResumeAsync(ResumeContext<int, JsonNode?> context) =>
            new(Complete(Settings[0]?["name"] is not null));
    }

    private static async Task CheckFinished(string mode, Action<bool, string> check)
    {
        var source = Definition("finished-source", Prefix());
        await using var actor = await WaitingActor.StartAsync(source, mode);
        var state = Json.Read<NativeState>(actor.Checkpoint());
        check(actor.Status() == InstanceStatus.Finished && state.Started && state.Results.Count == 0,
            "the completed Sequence retains its started marker and no live result nodes");
        check(StructuredMigration.Validate(source, Definition("unrelated", Wf.Set("unrelated", "output", 2)), state)
            == StructuredMigrationFinding.UnsupportedCheckpoint, "an empty completed checkpoint is refused");
    }

    private static Node Prefix() => Wf.Set("prefix", "output", "prefix");
    private static Node Wait() => TestWf.Event("wait", "ready");
    private static Workflow Definition(string id, params Node[] children) =>
        Wf.Workflow(id, TestWf.Sequence("sequence", children), ("output", null));

    private sealed class WaitingActor(InMemoryStore store, InMemoryActorFixture foundation, Contract.BoundScope scope, Contract.IIngress ingress,
        Contract.ActorRef actor, IScopeActivation owner) : IAsyncDisposable
    {
        internal static async Task<WaitingActor> StartAsync(Workflow source, string mode, string? trigger = null, bool singleTurn = false)
        {
            const long now = 1_701_800_000_000;
            var store = new InMemoryStore(1, () => now);
            var scope = ContractScopes.Bind("acme");
            var foundation = new InMemoryActorFixture(store, "migration-validation", 16);
            var ingress = foundation.Ingress;
            var runtime = new PublicRuntime(ingress, foundation.Reads);
            var registry = new WorkflowRegistry().Add(source);
            var start = NativeExecutionModel.Start(source.Id, mode, triggerNode: trigger, trigger: trigger is null ? null : JsonValue.Create("receipt"));
            var actor = (await runtime.StartAsync(scope, "validate", start)).Actor!.Value;
            var adapter = foundation.Bind(new PublicWorkflow([new NativeExecutionModel(registry)]));
            var worker = new Worker("validate", 0, store, adapter, new WorkerOptions { Monotonic = () => 0, PassTurnBudget = singleTurn ? 1 : 500 });
            var owner = (await new DurableHost([worker])
                .ActivateAsync(0))!;
            var instance = new WaitingActor(store, foundation, scope, ingress, actor, owner);
            if (singleTurn)
            {
                for (var step = 0; step < 20 && foundation.ReadCheckpoint(scope.Tenant, actor.Id) is null; step++)
                    await instance.PumpAsync(1);
            }
            else await instance.PumpAsync();
            return instance;
        }

        internal string Checkpoint() => foundation.ReadCheckpoint(scope.Tenant, actor.Id)?.State
            ?? throw new InvalidOperationException("The Native checkpoint was not committed.");
        internal bool HasPendingJob(string key)
        {
            var row = foundation.ReadCheckpoint(scope.Tenant, actor.Id)!;
            return store.Messages.GetValueOrDefault(InboxKey.Ticket(row.Id, key, row.Creation)) is { Done: false };
        }
        internal InstanceStatus Status() => foundation.ReadCheckpoint(scope.Tenant, actor.Id)!.Status;

        internal async Task PublishAsync(string key = "ready")
        {
            await ingress.SendAsync(scope, new Contract.Target.Event("event:" + key), key, "published", "yes");
            await PumpAsync();
        }

        private async Task PumpAsync(int passes = 20)
        {
            for (var pass = 0; pass < passes; pass++)
            {
                await owner.WokenAsync(null);
                await owner.RunAsync();
                await Task.Yield();
            }
        }

        public ValueTask DisposeAsync() => owner.DisposeAsync();
    }
}
