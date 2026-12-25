using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa.Primitives.Models;
using Elsa.Workflows.Runtime.Core.Models;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static Elsa.Workflows.Runtime.KernelHost.Tests.Compiled;
using Activities = Elsa.Activities;
using Contract = Kernel.Foundation.Contracts;
using Native = Kernel.Native;

namespace Elsa.Workflows.Runtime.KernelHost.Tests;

/// <summary>
/// Spec 1265 (ADR 0101 slice 4, #6396): a composite a module installs on the public contract
/// (<see cref="Activities.CompositeActivity"/>, registered with <c>AddActivity</c>) maps and runs on the kernel host. The
/// engine creates the class for each callback and lets it decide over its children.
/// </summary>
public sealed class InstalledCompositeTests
{
    private const string InOrder = "Tests.RunInOrder";
    private const string TryFirst = "Tests.TryInOrder";
    private const string RetryOnce = "Tests.RetryOnce";
    private const string MigrateTail = "Tests.MigrateTail";
    private const string Repeat = "Tests.Repeat";
    private const string Pick = "Tests.Pick";
    private const string FirstWins = "Tests.FirstWins";
    private const string Stall = "Tests.Stall";
    private const string Throw = "Tests.Throw";
    private const string Undeclared = "Tests.Undeclared";
    private const string UndeclaredResult = "Tests.UndeclaredResult";
    private const string Versioned = "Tests.Versioned";
    private const string Outside = "Tests.Outside";
    private const string Leaf = "Tests.Leaf";
    private const string Stranger = "Tests.Stranger";
    private const string Canceller = "Tests.Canceller";
    private const string Recorder = "Tests.Recorder";
    private const string Faulter = "Tests.Faulter";
    private const string Connected = "Tests.Connected";
    private const string Reader = "Tests.Reader";
    private const string Finisher = "Tests.Finisher";
    private const string SelectOutcomes = "Tests.SelectOutcomes";
    private const string ObserveOutcomes = "Tests.ObserveOutcomes";

    // ---- runs ------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_composite_runs_the_children_it_schedules_and_completes_with_its_result()
    {
        var root = Sequence("root",
            Composite("runner", InOrder, [Literal("Prefix", "ran", "String")], [Slot("Steps",
                WriteLine("first", Literal("text", "first")),
                WriteLine("second", Literal("text", "second")))]),
            WriteLine("after", ResultMember("text", "runner", "$result", "summary")));

        var (turn, output) = await RunAsync(root);

        Assert.True(turn.Status == Contract.ActorStatus.Finished, turn.Output?.ToJsonString());
        Assert.Equal(["first", "second", "ran:2"], Lines(output));
    }

    [Fact]
    public async Task Its_state_survives_between_callbacks_only_as_committed_state()
    {
        // A waiting child ends the turn; the composite's next callback runs in another turn on a new object.
        var root = Composite("runner", InOrder, [Literal("Prefix", "resumed", "String")], [Slot("Steps",
            WriteLine("first", Literal("text", "first")),
            Node("wait", Types.Event, [Literal("EventName", "acme.ready", "String")]),
            WriteLine("third", Literal("text", "third")))]);
        var (model, workflow, output) = Model(Executable(Sequence("root", root, WriteLine("after", ResultMember("text", "runner", "$result", "summary")))));

        var waiting = await NativeTurn.StartAsync(model, workflow);
        Assert.Equal(Contract.ActorStatus.Running, waiting.Status);
        var state = Assert.Single(waiting.Native.Frames.Values, frame => frame.Node == "runner").State!.AsObject();
        Assert.Equal(1, state["version"]!.GetValue<int>());
        Assert.Equal(2, state["state"]!["index"]!.GetValue<int>());

        var resumed = await waiting.DeliverAsync(model, Resume("acme.ready"));

        Assert.True(resumed.Status == Contract.ActorStatus.Finished, resumed.Output?.ToJsonString());
        Assert.Equal(["first", "third", "resumed:3"], Lines(output));
    }

    [Fact]
    public async Task A_private_variables_member_is_not_a_published_scope_declaration()
    {
        var root = Composite("container", InOrder, slots: [Slot("Steps",
                Node("wait", Types.Event, [Literal("EventName", "continue", "String")]))],
            // Even a payload indistinguishable from the historical declaration shape belongs to this registration.
            structure: Structure("tests.in-order.structure", new { variables = new[] { Variable("private", "Private", "module-value") } }));
        var (model, workflow, _) = Model(Executable(root));

        var suspended = await NativeTurn.StartAsync(model, workflow);

        Assert.Equal(Contract.ActorStatus.Running, suspended.Status);
        Assert.Single(suspended.Native.Waits);
        Assert.Null(suspended.Native.LexicalScopes);

        var resumed = await suspended.DeliverAsync(model, Resume("continue"));
        Assert.Equal(Contract.ActorStatus.Finished, resumed.Status);
    }

    [Fact]
    public async Task An_external_composite_reopens_typed_scope_declarations_without_interpreting_private_structure()
    {
        var structure = Structure("tests.in-order.structure", new { variables = new { privateData = "kept" } }) with
        {
            ScopeDeclarations = [Variable("local", "Local", "before-wait")]
        };
        var reopenedStructure = JsonSerializer.Deserialize<ExecutableActivityStructure>(JsonSerializer.SerializeToElement(structure))!;
        Assert.Equal("kept", reopenedStructure.Payload.GetProperty("variables").GetProperty("privateData").GetString());
        var root = Composite("external-scope", InOrder, slots: [Slot("Steps",
                WriteLine("before", VariableRead("text", "local", "external-scope")),
                Intrinsic("write", WorkflowIntrinsicKind.Set, new RuntimeVariableReference("local", "external-scope"),
                    Literal(WorkflowIntrinsicInputKeys.Value, "after-wait", "String")),
                Node("wait", Types.Event, [Literal("EventName", "continue", "String")]),
                WriteLine("after", VariableRead("text", "local", "external-scope")))], structure: reopenedStructure);
        var definition = Executable(root);
        var (model, workflow, output) = Model(definition);
        var waiting = await NativeTurn.StartAsync(model, workflow);

        Assert.Equal(Contract.ActorStatus.Running, waiting.Status);
        Assert.Single(waiting.Native.Waits);
        Assert.Single(waiting.Native.LexicalScopes!);
        Assert.Equal(["before-wait"], Lines(output));

        var (reopened, _, after) = Model(definition);
        var resumed = await waiting.DeliverAsync(reopened, Resume("continue"));
        Assert.Equal(Contract.ActorStatus.Finished, resumed.Status);
        Assert.Equal(waiting.Instance.Ref, resumed.Instance.Ref);
        Assert.Equal(["after-wait"], Lines(after));
        Assert.Null(resumed.Native.LexicalScopes);
    }

    [Theory]
    [InlineData("multiple", "Notify|Approved", false)]
    [InlineData("empty", "", false)]
    [InlineData("named-faulted", "Faulted", false)]
    [InlineData("fault", "", true)]
    public async Task A_registered_composite_preserves_ordered_child_selection_and_distinguishes_an_incident(
        string mode, string selection, bool faulted)
    {
        var root = Composite("observer", ObserveOutcomes, slots: [Slot("Steps",
            Composite("select", SelectOutcomes, [Literal("Mode", mode, "String")]))]);
        var executable = WithIncidentStrategy(Executable(root), IncidentStrategyBuiltIns.ContinueWithIncidentsReference);
        var (model, workflow, _) = Model(executable);

        var turn = await NativeTurn.StartAsync(model, workflow);

        Assert.Equal(Contract.ActorStatus.Finished, turn.Status);
        Assert.Equal(selection, turn.Native.Results["observer"]!["selection"]!.GetValue<string>());
        Assert.Equal(faulted, turn.Native.Results["observer"]!["faulted"]!.GetValue<bool>());
    }

    [Fact]
    public async Task It_reads_its_compiled_structure_and_the_children_of_a_slot()
    {
        var root = Composite("picker", Pick, slots: [Slot("Options",
                WriteLine("a", Literal("text", "a")),
                WriteLine("b", Literal("text", "b")))],
            structure: Structure("tests.pick.structure", new { choose = "b" }));

        var (turn, output) = await RunAsync(root);

        Assert.True(turn.Status == Contract.ActorStatus.Finished, turn.Output?.ToJsonString());
        Assert.Equal(["b"], Lines(output));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_live_composite_migration_preserves_the_original_wait_and_checks_the_contract(bool supportsMigration)
    {
        ExecutableNode Root(string tail) => Composite("parent", supportsMigration ? MigrateTail : InOrder,
            slots: [Slot("Steps", WriteLine("first", Literal("text", "first")),
                Node("wait", Types.Event, [Literal("EventName", "continue", "String")]),
                WriteLine(tail, Literal("text", tail)))],
            structure: supportsMigration ? Structure("tests.migrate-tail.structure", new { steps = new[] { "first", "wait", tail } }) : null);

        var source = ExecutableOf("artifact-before", "definition", Root("old-tail"));
        var target = Map(ExecutableOf("artifact-after", "definition", Root("new-tail")));
        var (model, workflow, output) = Model(source, additionalWorkflow: target);
        var waiting = await NativeTurn.StartAsync(model, workflow);
        Assert.Equal(Contract.ActorStatus.Running, waiting.Status);
        Assert.Equal(["first"], Lines(output));
        Assert.Single(waiting.Native.Waits);
        var sourceBytes = JsonSerializer.Serialize(waiting.Native);

        var refusal = model.PrepareMigration(waiting.Instance, waiting.Native, target.Id, out var selection, out var prepared);
        Assert.Equal(sourceBytes, JsonSerializer.Serialize(waiting.Native));

        if (!supportsMigration)
        {
            Assert.Equal(nameof(Native.StructuredMigrationFinding.UnsupportedCheckpoint), refusal);
            Assert.Null(selection);
            Assert.Null(prepared);
            var original = await waiting.DeliverAsync(model, Resume("continue"));
            Assert.Equal(workflow.ExecutableSelection, original.Instance.ExecutableSelection);
            Assert.Equal(["first", "old-tail"], Lines(output));
            return;
        }

        Assert.Null(refusal);
        Assert.Equal(target.ExecutableSelection, selection);
        var checkpoint = Assert.IsType<Native.NativeState>(prepared);
        Assert.Equal(waiting.Native.Waits, checkpoint.Waits);
        var parent = Assert.Single(checkpoint.Frames.Values, frame => frame.Node == "parent");
        Assert.True(parent.State!["state"]!["migrated"]!.GetValue<bool>());

        var completed = await waiting.DeliverMigratedAsync(model, target, checkpoint, Resume("continue"));

        Assert.Equal(waiting.Instance.Ref, completed.Instance.Ref);
        Assert.Equal(target.ExecutableSelection, completed.Instance.ExecutableSelection);
        Assert.Equal(Contract.ActorStatus.Finished, completed.Status);
        Assert.Equal(["first", "new-tail"], Lines(output));
    }

    [Fact]
    public async Task A_registered_composite_exposes_its_declared_start_path()
    {
        var root = Composite("picker", Pick, slots: [Slot("Options",
                Node("ordinary", Types.Event, [Literal("EventName", "ordinary", "String")]),
                Node("entry", Types.Event, [Literal("EventName", "entry", "String")]))],
            structure: Structure("tests.pick.structure", new { choose = "entry" }));
        var (model, workflow, _) = Model(Executable(root));

        Assert.Equal("entry", Assert.Single(Native.NativeStartTriggers.StartEvents(workflow)).Id);

        var turn = await NativeTurn.StartAsync(model, workflow, triggerNode: "entry", trigger: JsonValue.Create("delivered"));
        Assert.Equal(Contract.ActorStatus.Finished, turn.Status);
        Assert.Equal("delivered", turn.Native.Results["entry"]!["Payload"]!.GetValue<string>());
        Assert.DoesNotContain("ordinary", turn.Native.Results.Keys);
    }

    [Fact]
    public async Task A_child_it_runs_more_than_once_gets_one_iteration_path_per_pass()
    {
        var calls = new List<Native.NativeHostedCall>();
        var root = Composite("repeat", Repeat, [Literal("Times", 3, "Int32")], [Slot("Body", InstalledActivityTests.Installed("call"))]);
        var (model, workflow, _) = Model(Executable(root), new Recording(calls).ExecuteAsync);

        var turn = await NativeTurn.StartAsync(model, workflow);

        Assert.True(turn.Status == Contract.ActorStatus.Finished, turn.Output?.ToJsonString());
        Assert.Equal(["repeat=0", "repeat=1", "repeat=2"], calls.Select(call => call.IterationPath));
        Assert.Equal(3, calls.Select(call => call.EffectKey).Distinct().Count());
    }

    [Fact]
    public async Task External_composite_iteration_values_keep_their_declaring_scope()
    {
        var root = Sequence("root", Composite("repeat", Repeat, [Literal("Times", 2, "Int32")], [Slot("Body",
            Sequence("body", SetOutput("local", "iteration", VariableRead("value", "pass", "repeat")),
                SetOutput("external", "outer", VariableRead("value", "pass", WorkflowScope))))],
            Structure("tests.repeat.structure", new { iterationValues = new[] { "pass" } })));
        var (model, workflow, _) = Model(Executable(root, Variable("pass", "pass", 19, "Int32")));

        var turn = await NativeTurn.StartAsync(model, workflow);

        Assert.Equal(Contract.ActorStatus.Finished, turn.Status);
        Assert.Equal(1, turn.Output!["iteration"]!.GetValue<int>());
        Assert.Equal(19, turn.Output!["outer"]!.GetValue<int>());
    }

    [Fact]
    public async Task Completing_cancels_a_child_that_still_runs()
    {
        var root = Composite("race", FirstWins, slots: [Slot("Branches",
            Node("wait", Types.Event, [Literal("EventName", "acme.never", "String")]),
            WriteLine("quick", Literal("text", "quick")))]);

        var (turn, output) = await RunAsync(root);

        Assert.True(turn.Status == Contract.ActorStatus.Finished, turn.Output?.ToJsonString());
        Assert.Equal(["quick"], Lines(output));
        Assert.Empty(turn.Native.Waits);
        Assert.NotEmpty(turn.Unsubscribed);
    }

    // ---- faults and cancellation -----------------------------------------------------------------------------------

    [Fact]
    public async Task A_child_fault_faults_the_composite_and_the_run()
    {
        var root = Composite("runner", InOrder, slots: [Slot("Steps", FaultNode("broken"), WriteLine("never", Literal("text", "never")))]);

        var (turn, output) = await RunAsync(root);

        Assert.Equal(Contract.ActorStatus.Faulted, turn.Status);
        Assert.Equal("acme.line.invalid", turn.SubStatus);
        Assert.Empty(Lines(output));
    }

    [Fact]
    public async Task A_composite_that_handles_a_child_fault_goes_on_and_the_run_keeps_the_incident()
    {
        // Under Fault, as for any composite, the child's incident ends the run once the work left is done.
        var root = Composite("try", TryFirst, slots: [Slot("Attempts", FaultNode("broken"), WriteLine("fallback", Literal("text", "fallback")))]);

        var (turn, output) = await RunAsync(root);

        Assert.Equal(["fallback"], Lines(output));
        Assert.Equal(Contract.ActorStatus.Faulted, turn.Status);
        Assert.Equal("acme.line.invalid", turn.SubStatus);
    }

    [Fact]
    public async Task Under_continue_with_incidents_a_faulted_child_reaches_the_composite_as_completed_on_Faulted()
    {
        var root = Sequence("root",
            Composite("try", TryFirst, slots: [Slot("Attempts", FaultNode("broken"), WriteLine("fallback", Literal("text", "fallback")))]),
            WriteLine("after", ResultMember("text", "try", "$result", "heard")));
        var (model, workflow, output) = Model(WithIncidentStrategy(Executable(root), IncidentStrategyBuiltIns.ContinueWithIncidentsReference));

        var turn = await NativeTurn.StartAsync(model, workflow);

        Assert.True(turn.Status == Contract.ActorStatus.Finished, turn.Output?.ToJsonString());
        Assert.Equal(["Faulted"], Lines(output));
    }

    [Fact]
    public async Task A_registered_composite_prepares_retry_from_its_committed_state()
    {
        var invocations = new List<Native.NativeHostedCall>();
        var root = Composite("parent", RetryOnce, slots: [Slot("Child", Composite("child", Leaf))]);
        var (model, workflow, _) = Model(Executable(root), (call, _) =>
        {
            invocations.Add(call);
            return ValueTask.FromResult(invocations.Count == 1
                ? new Native.Transition(Native.TransitionKind.Fault,
                    Fault: new Native.ActivityFault("tests.retry", "Retry this child."))
                : new Native.Transition(Native.TransitionKind.Complete, null, "Done"));
        });
        workflow.InterventionRequested = true;

        var waiting = await NativeTurn.StartAsync(model, workflow);
        Assert.Equal(Contract.ActorStatus.Running, waiting.Status);
        Assert.Single(invocations);
        var child = Assert.Single(waiting.Native.Frames.Values, frame => frame.Node == "child");
        var incident = Assert.IsType<Native.NativeIntervention>(child.Intervention);
        var request = new Native.NativeRetry("retry-1", child.Id, incident.Id, "Verified retry");
        var payload = JsonSerializer.Serialize(request);
        var stale = JsonSerializer.Serialize(request with { Id = "stale-source" });
        var accepted = await waiting.DeliverAsync(model,
            new Contract.Message("accept-retry", Native.NativeRetry.Kind, payload),
            new Contract.Message("repeat-retry", Native.NativeRetry.Kind, payload),
            new Contract.Message("retired-source", Native.NativeRetry.Kind, stale));
        Assert.Single(invocations);
        var retry = Assert.Single(accepted.Native.Retries!).Value;
        Assert.Equal(child.Id, retry.Source.Id);
        Assert.DoesNotContain(child.Id, accepted.Native.Frames.Keys);
        Assert.Equal(retry.Successor, Assert.Single(accepted.Native.Agenda).Frame);

        var resumed = await accepted.ResumeAsync(model);

        Assert.Equal(Contract.ActorStatus.Finished, resumed.Status);
        Assert.Equal(2, invocations.Count);
        Assert.NotEqual(invocations[0].Frame, invocations[1].Frame);
        Assert.True(resumed.Native.Results["parent"]!["prepared"]!.GetValue<bool>());
        Assert.Contains("retry-1", resumed.Native.Retries!.Keys);
    }

    [Fact]
    public async Task A_callback_that_throws_faults_the_composite_and_nothing_it_scheduled_runs()
    {
        var root = Composite("thrower", Throw, slots: [Slot("Steps", WriteLine("scheduled", Literal("text", "scheduled")))]);

        var (turn, output) = await RunAsync(root);

        Assert.Equal(Contract.ActorStatus.Faulted, turn.Status);
        Assert.Equal("exception", turn.SubStatus);
        Assert.Contains("InvalidOperationException", turn.Output!["Message"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.Empty(Lines(output));
    }

    [Theory]
    [InlineData(Stall, InstalledComposites.StalledCode)]
    [InlineData(Undeclared, "hosted.outcome-undeclared")]
    [InlineData(UndeclaredResult, "hosted.result-undeclared")]
    [InlineData(Stranger, InstalledComposites.ChildUnknownCode)]
    [InlineData(Canceller, InstalledComposites.ActivationUnknownCode)]
    [InlineData(Recorder, InstalledComposites.RecordUnsupportedCode)]
    public async Task A_composite_that_breaks_the_contract_faults_with_a_stable_code(string type, string code)
    {
        var root = Composite("composite", type, slots: [Slot("Steps", WriteLine("child", Literal("text", "child")))]);

        var (turn, _) = await RunAsync(root);

        Assert.Equal(Contract.ActorStatus.Faulted, turn.Status);
        Assert.Equal(code, turn.SubStatus);
    }

    [Fact]
    public async Task A_composite_records_a_text_entry_with_its_activation_identity()
    {
        var root = Composite("composite", Recorder, [Literal("WriteText", true, "Boolean")],
            slots: [Slot("Steps", WriteLine("child", Literal("text", "child")))]);

        var (turn, _) = await RunAsync(root);

        Assert.Equal(Contract.ActorStatus.Finished, turn.Status);
        Assert.Contains(turn.Recorded, entry => entry.ValueKind == JsonValueKind.String &&
            entry.GetString() == "activity:f1:composite:j:f1:pretend");
    }

    [Fact]
    public async Task A_throw_after_the_composite_completed_changes_nothing()
    {
        var (turn, _) = await RunAsync(Composite("finisher", Finisher, slots: [Slot("Steps", WriteLine("child", Literal("text", "child")))]));

        Assert.True(turn.Status == Contract.ActorStatus.Finished, turn.Output?.ToJsonString());
    }

    [Fact]
    public async Task A_composite_that_faults_takes_the_children_it_scheduled_with_it()
    {
        var root = Composite("faulter", Faulter, slots: [Slot("Steps", WriteLine("scheduled", Literal("text", "scheduled")))]);

        var (turn, output) = await RunAsync(root);

        Assert.Equal(Contract.ActorStatus.Faulted, turn.Status);
        Assert.Equal("tests.faulter", turn.SubStatus);
        Assert.Empty(Lines(output));
    }

    [Fact]
    public async Task Cancelling_the_run_cancels_the_composite_and_its_waiting_child()
    {
        var root = Composite("runner", InOrder, slots: [Slot("Steps", Node("wait", Types.Event, [Literal("EventName", "acme.ready", "String")]))]);
        var (model, workflow, _) = Model(Executable(root));
        var waiting = await NativeTurn.StartAsync(model, workflow);
        Assert.Equal(Contract.ActorStatus.Running, waiting.Status);

        var cancelled = await waiting.DeliverAsync(model, new Contract.Message("cancel-1", Native.NativeKinds.Cancel));

        Assert.Equal(Contract.ActorStatus.Cancelled, cancelled.Status);
        Assert.Empty(cancelled.Native.Frames);
        Assert.Empty(cancelled.Native.Waits);
    }

    [Fact]
    public async Task State_written_by_an_earlier_state_version_is_migrated_before_the_next_callback()
    {
        var root = Sequence("root",
            Composite("versioned", Versioned, slots: [Slot("Steps", Node("wait", Types.Event, [Literal("EventName", "acme.ready", "String")]))]),
            WriteLine("after", ResultMember("text", "versioned", "$result", "count")));
        var (model, workflow, output) = Model(Executable(root));
        var waiting = await NativeTurn.StartAsync(model, workflow);
        // The instance was saved by the class's first state version.
        waiting.Native.Frames.Values.Single(frame => frame.Node == "versioned").State =
            new JsonObject { ["version"] = 1, ["state"] = new JsonObject { ["count"] = 41 } };

        var resumed = await waiting.DeliverAsync(model, Resume("acme.ready"));

        Assert.True(resumed.Status == Contract.ActorStatus.Finished, resumed.Output?.ToJsonString());
        Assert.Equal(["42"], Lines(output));
    }

    [Fact]
    public async Task State_of_a_version_the_class_cannot_read_faults_the_composite_with_its_code()
    {
        var root = Composite("versioned", Versioned, slots: [Slot("Steps", Node("wait", Types.Event, [Literal("EventName", "acme.ready", "String")]))]);
        var (model, workflow, _) = Model(Executable(root));
        var waiting = await NativeTurn.StartAsync(model, workflow);
        // Saved by a later state version than the installed class knows.
        waiting.Native.Frames.Values.Single(frame => frame.Node == "versioned").State =
            new JsonObject { ["version"] = 3, ["state"] = new JsonObject { ["count"] = 1 } };

        var resumed = await waiting.DeliverAsync(model, Resume("acme.ready"));

        Assert.Equal(Contract.ActorStatus.Faulted, resumed.Status);
        Assert.Equal("activity.state.version.unsupported", resumed.SubStatus);
    }

    [Fact]
    public async Task An_input_the_class_reads_on_demand_evaluates_in_the_callback()
    {
        var root = Sequence("root",
            Composite("reader", Reader, [Literal("Late", "read late", "String")], [Slot("Steps", WriteLine("child", Literal("text", "child")))]),
            WriteLine("after", ResultMember("text", "reader", "$result", "text")));

        var (turn, output) = await RunAsync(root);

        Assert.True(turn.Status == Contract.ActorStatus.Finished, turn.Output?.ToJsonString());
        Assert.Equal(["child", "read late"], Lines(output));
    }

    [Fact]
    public async Task A_binding_that_does_not_evaluate_faults_the_node_and_nothing_it_scheduled_runs()
    {
        // No expression evaluator is composed, so reading the input fails after the child was scheduled.
        var root = Composite("reader", Reader, [Expression("Late", "javascript", "'late'", "String")],
            [Slot("Steps", WriteLine("child", Literal("text", "child")))]);

        var (turn, output) = await RunAsync(root);

        Assert.Equal(Contract.ActorStatus.Faulted, turn.Status);
        Assert.Contains("'Late'", turn.Output!["Message"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.Empty(Lines(output));
    }

    [Fact]
    public async Task An_input_value_the_property_cannot_take_faults_the_composite()
    {
        var root = Composite("repeat", Repeat, [Literal("Times", "many", "String")], [Slot("Body", WriteLine("child", Literal("text", "child")))]);

        var (turn, output) = await RunAsync(root);

        Assert.Equal(Contract.ActorStatus.Faulted, turn.Status);
        Assert.Equal(InstalledComposites.InputInvalidCode, turn.SubStatus);
        Assert.Empty(Lines(output));
    }

    [Fact]
    public async Task A_composite_whose_registration_is_gone_faults_with_its_code()
    {
        var (model, workflow, _) = Model(Executable(Composite("runner", InOrder, slots: [Slot("Steps", WriteLine("first", Literal("text", "first")))])),
            runner: new KernelActivityRegistry([], []));

        var turn = await NativeTurn.StartAsync(model, workflow);

        Assert.Equal(Contract.ActorStatus.Faulted, turn.Status);
        Assert.Equal(InstalledComposites.UnregisteredCode, turn.SubStatus);
    }

    [Fact]
    public async Task A_host_that_runs_no_installed_composites_faults_the_node()
    {
        var workflow = Map(Executable(Composite("runner", InOrder, slots: [Slot("Steps", WriteLine("first", Literal("text", "first")))])));

        var turn = await NativeTurn.StartAsync(workflow, new FixtureNativeOptions());

        Assert.Equal(Contract.ActorStatus.Faulted, turn.Status);
        Assert.Equal("hosted.unavailable", turn.SubStatus);
    }

    // ---- mapping ---------------------------------------------------------------------------------------------------

    [Fact]
    public void A_composite_maps_to_an_installed_composite_node_with_its_children_in_their_slots()
    {
        var workflow = Map(Executable(Composite("picker", Pick, slots: [Slot("Options", WriteLine("a", Literal("text", "a")))],
            structure: Structure("tests.pick.structure", new { choose = "a" }))));

        var node = workflow.Nodes["picker"];
        Assert.Equal(typeof(Native.HostedComposite), node.Type);
        Assert.Equal(Pick, node.Hosted!.Activity);
        Assert.Equal("1.0.0", node.Hosted.PinnedVersion);
        Assert.False(node.External);
        Assert.Equal("Options", Assert.Single(node.Children).Slot);
        Assert.Equal("a", node.Structure!["choose"]!.GetValue<string>());
    }

    [Fact]
    public void A_composite_node_keeps_every_outcome_its_registration_declares()
    {
        var workflow = Map(Executable(Composite("try", TryFirst, slots: [Slot("Attempts", WriteLine("a", Literal("text", "a")))])));

        Assert.Equal(["Done", "Exhausted"], workflow.Nodes["try"].Hosted!.Outcomes.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void A_read_of_a_result_the_composite_does_not_declare_is_refused()
    {
        var root = Sequence("root",
            Composite("runner", InOrder, slots: [Slot("Steps", WriteLine("first", Literal("text", "first")))]),
            WriteLine("after", Result("text", "runner", "missing")));

        var refused = Assert.Throws<NativeMappingRefusedException>(() => Map(Executable(root)));

        Assert.Contains("has no result 'missing'", refused.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void Recovery_material_tells_composites_apart_by_their_compiled_structure()
    {
        Native.Workflow Of(string choose) => Map(Executable(Composite("picker", Pick,
            slots: [Slot("Options", WriteLine("a", Literal("text", "a")), WriteLine("b", Literal("text", "b")))],
            structure: Structure("tests.pick.structure", new { choose }))));

        var material = Native.NativeRecoveryMaterial.Describe(Of("a"));

        Assert.False(JsonNode.DeepEquals(material, Native.NativeRecoveryMaterial.Describe(Of("b"))));
    }

    [Fact]
    public void A_child_in_a_slot_the_registration_does_not_declare_is_refused()
    {
        var refused = Assert.Throws<NativeMappingRefusedException>(() =>
            Map(Executable(Composite("runner", InOrder, slots: [Slot("Elsewhere", WriteLine("a", Literal("text", "a")))]))));

        Assert.Equal("runner", refused.Node);
        Assert.Contains("Child slot 'Elsewhere'", refused.Reason, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("tests.other.structure", "1.0.0")]
    [InlineData("tests.pick.structure", "2.0.0")]
    public void A_structure_of_another_kind_or_schema_is_refused(string kind, string version)
    {
        var refused = Assert.Throws<NativeMappingRefusedException>(() =>
            Map(Executable(Composite("picker", Pick, slots: [Slot("Options", WriteLine("a", Literal("text", "a")))],
                structure: Structure(kind, new { choose = "a" }, version)))));

        Assert.Equal("picker", refused.Node);
        Assert.Contains("compiled structure", refused.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void A_composite_with_a_credential_input_is_refused()
    {
        var refused = Assert.Throws<NativeMappingRefusedException>(() =>
            Map(Executable(Composite("outside", Outside, slots: [Slot("Steps", WriteLine("a", Literal("text", "a")))]))));

        Assert.Equal("outside", refused.Node);
        Assert.Equal("ApiKey", refused.Input);
        Assert.Contains("calls nothing outside", refused.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void A_composite_with_a_connection_input_is_refused()
    {
        var refused = Assert.Throws<NativeMappingRefusedException>(() =>
            Map(Executable(Composite("connected", Connected, slots: [Slot("Steps", WriteLine("a", Literal("text", "a")))]))));

        Assert.Equal("Database", refused.Input);
        Assert.Contains("calls nothing outside", refused.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void A_composite_placed_in_the_background_is_refused()
    {
        var node = Composite("runner", InOrder, slots: [Slot("Steps", WriteLine("a", Literal("text", "a")))]);
        var background = new ExecutableNode(node.ExecutableNodeId, node.ExecutableNodeId, node.ActivityType, node.ActivityTypeVersion,
            new Elsa.Activities.Runtime.Core.Models.RuntimeActivityDescriptor(node.DescriptorType, node.DescriptorSchemaVersion, node.DescriptorPayload),
            node.InputBindings, node.Metadata, ActivityExecutionPlacement.Background, node.ChildSlots, node.Structure);

        var refused = Assert.Throws<NativeMappingRefusedException>(() => Map(Executable(background)));

        Assert.Contains("cannot be placed in the background", refused.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void A_leaf_on_the_public_contract_is_available_and_maps_its_pin()
    {
        var workflow = Map(Executable(Composite("leaf", Leaf)));
        Assert.Equal(Leaf, workflow.Root.Hosted!.Activity);
        Assert.Equal("1.0.0", workflow.Root.Hosted.PinnedVersion);
        var registry = new KernelActivityRegistry(Registrations(), []);
        Assert.Null(registry.Find(Leaf, "1.0.0")!.Unavailable);
        Assert.Null(registry.Find(InOrder, "1.0.0")!.Unavailable);
    }

    [Fact]
    public void A_class_with_child_activities_on_the_old_contract_is_refused_with_the_way_to_run_it()
    {
        var reason = RegisteredLeafInvocation.Refusal(typeof(OldContractComposite));

        Assert.NotNull(reason);
        Assert.Contains("Elsa.Activities.CompositeActivity", reason, StringComparison.Ordinal);
        Assert.Contains("AddActivity", reason, StringComparison.Ordinal);
    }

    // ---- harness ---------------------------------------------------------------------------------------------------

    private static ExecutableNode Composite(string id, string type, RuntimeInputBinding[]? inputs = null, ExecutableChildSlot[]? slots = null,
        ExecutableActivityStructure? structure = null) =>
        Node(id, type, inputs, structure, slots, descriptorType: Activities.ActivityRegistry.CatalogConsumer);

    private static ExecutableNode FaultNode(string id) =>
        Node(id, Types.Fault, [Literal("code", "acme.line.invalid", "String"), Literal("message", "Order line 1 is invalid.", "String")]);

    private static Contract.Message Resume(string name) =>
        new($"resume-{name}", Native.NativeKinds.Resume, JsonSerializer.Serialize(new Native.ResumeStimulus(name, null)));

    private static IReadOnlyList<Activities.ActivityRegistration> Registrations()
    {
        IServiceCollection services = new ServiceCollection();
        Activities.ActivityServiceCollectionExtensions.AddActivity<RunInOrderActivity>(services);
        Activities.ActivityServiceCollectionExtensions.AddActivity<TryInOrderActivity>(services);
        Activities.ActivityServiceCollectionExtensions.AddActivity<RetryOnceActivity>(services);
        Activities.ActivityServiceCollectionExtensions.AddActivity<MigrateTailActivity>(services);
        Activities.ActivityServiceCollectionExtensions.AddActivity<RepeatActivity>(services);
        Activities.ActivityServiceCollectionExtensions.AddActivity<PickActivity>(services);
        Activities.ActivityServiceCollectionExtensions.AddActivity<FirstWinsActivity>(services);
        Activities.ActivityServiceCollectionExtensions.AddActivity<StallActivity>(services);
        Activities.ActivityServiceCollectionExtensions.AddActivity<ThrowActivity>(services);
        Activities.ActivityServiceCollectionExtensions.AddActivity<UndeclaredActivity>(services);
        Activities.ActivityServiceCollectionExtensions.AddActivity<UndeclaredResultActivity>(services);
        Activities.ActivityServiceCollectionExtensions.AddActivity<VersionedActivity>(services);
        Activities.ActivityServiceCollectionExtensions.AddActivity<OutsideActivity>(services);
        Activities.ActivityServiceCollectionExtensions.AddActivity<LeafActivity>(services);
        Activities.ActivityServiceCollectionExtensions.AddActivity<StrangerActivity>(services);
        Activities.ActivityServiceCollectionExtensions.AddActivity<CancellerActivity>(services);
        Activities.ActivityServiceCollectionExtensions.AddActivity<RecorderActivity>(services);
        Activities.ActivityServiceCollectionExtensions.AddActivity<FaulterActivity>(services);
        Activities.ActivityServiceCollectionExtensions.AddActivity<ConnectedActivity>(services);
        Activities.ActivityServiceCollectionExtensions.AddActivity<ReaderActivity>(services);
        Activities.ActivityServiceCollectionExtensions.AddActivity<FinisherActivity>(services);
        Activities.ActivityServiceCollectionExtensions.AddActivity<SelectOutcomesActivity>(services);
        Activities.ActivityServiceCollectionExtensions.AddActivity<ObserveOutcomesActivity>(services);
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        return [.. scope.ServiceProvider.GetServices<Activities.ActivityRegistration>()];
    }

    private static Activities.IActivityRegistry Registry() =>
        new KernelActivityRegistry([.. FixtureActivityRegistry(KernelHostCapabilities.All).All, .. Registrations(), InstalledLeaf.Value], [],
            PrimitiveServices);

    // An installed leaf on the old contract, which runs through the installed-activity bridge.
    private static readonly Lazy<Activities.ActivityRegistration> InstalledLeaf = new(() => LegacyActivitySource.Register(new Activities.ActivityRegistration(
        new Activities.ActivityDescriptor(InstalledActivityTests.Alias, "1.0.0", Activities.ActivityKind.Leaf, [new("customerId", "String", false)], [],
            ["Done", "Found"], [], null, false, Activities.SideEffectProfile.External, false, false, null, new("Get Customer")),
        _ => throw new InvalidOperationException("The installed-activity bridge runs this activity.")), typeof(InstalledActivityTests.GetCustomer)));

    private static Native.Workflow Map(WorkflowExecutable executable) =>
        NativeExecutableMapper.Map(executable, KernelHostCapabilities.All, null, activityRegistry: Registry());

    private static (Native.NativeExecutionModel Model, Native.Workflow Workflow, StringWriter Output) Model(WorkflowExecutable executable,
        Func<Native.NativeHostedCall, CancellationToken, ValueTask<Native.Transition>>? hosted = null,
        Activities.IActivityRegistry? runner = null, Native.Workflow? additionalWorkflow = null)
    {
        var workflow = Map(executable);
        var services = new ServiceCollection().AddSingleton(runner ?? Registry()).BuildServiceProvider();
        var output = new StringWriter();
        var workflows = new Native.WorkflowRegistry().Add(workflow);
        if (additionalWorkflow is not null) workflows.Add(additionalWorkflow);
        var model = new Native.NativeExecutionModel(workflows, new FixtureNativeOptions
        {
            ConsoleOutput = output,
            RunRegisteredLeaf = hosted,
            HostedComposites = new InstalledComposites(services.GetRequiredService<IServiceScopeFactory>())
        });
        return (model, workflow, output);
    }

    private static async Task<(NativeTurn Turn, StringWriter Output)> RunAsync(ExecutableNode root)
    {
        var (model, workflow, output) = Model(Executable(root));
        return (await NativeTurn.StartAsync(model, workflow), output);
    }

    private static string[] Lines(StringWriter output) =>
        output.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);

    private sealed class Recording(List<Native.NativeHostedCall> calls)
    {
        public ValueTask<Native.Transition> ExecuteAsync(Native.NativeHostedCall call, CancellationToken cancellationToken)
        {
            calls.Add(call);
            return ValueTask.FromResult(new Native.Transition(Native.TransitionKind.Complete, null, "Done"));
        }
    }

    // ---- composites a module installs ------------------------------------------------------------------------------

    private sealed record Progress(int Index);

    [Activities.Activity(InOrder), Activities.Version("1.0.0"), Activities.ActivityOutcome("Done")]
    [Activities.ActivityStructure("tests.in-order.structure", "1.0.0", SupportsScopedVariables = true)]
    [Activities.ActivityChildSlot("Steps", "steps", "Steps", Activities.ActivityChildSlotCardinalities.Many)]
    public sealed class RunInOrderActivity : Activities.CompositeActivity<JsonElement>
    {
        [Activities.ActivityInput] public string? Prefix { get; set; }

        public override void Execute(Activities.CompositeContext context) => Next(context, 0);

        public override void OnChildCompleted(Activities.CompositeContext context, Activities.ChildCompleted child) =>
            Next(context, context.GetState<Progress>()!.Index);

        private void Next(Activities.CompositeContext context, int index)
        {
            var steps = context.Children("Steps");
            if (index >= steps.Count)
            {
                context.Complete("Done", JsonSerializer.SerializeToElement(new { summary = $"{Prefix}:{steps.Count}" }));
                return;
            }
            context.SetState(new Progress(index + 1));
            context.Schedule(steps[index]);
        }
    }

    [Activities.Activity(SelectOutcomes), Activities.Version("1.0.0")]
    [Activities.ActivityOutcome("Notify"), Activities.ActivityOutcome("Approved"), Activities.ActivityOutcome("Faulted")]
    public sealed class SelectOutcomesActivity : Activities.CompositeActivity
    {
        [Activities.ActivityInput] public string Mode { get; set; } = "";

        public override void Execute(Activities.CompositeContext context)
        {
            switch (Mode)
            {
                case "multiple": context.CompleteWithOutcomes(["Notify", "Approved"]); break;
                case "empty": context.CompleteWithOutcomes([]); break;
                case "named-faulted": context.Complete("Faulted"); break;
                default: context.Fault(new("tests.selection-faulted", "Selection failed.")); break;
            }
        }

        public override void OnChildCompleted(Activities.CompositeContext context, Activities.ChildCompleted child) =>
            throw new InvalidOperationException("This activity has no children.");
    }

    [Activities.Activity(ObserveOutcomes), Activities.Version("1.0.0")]
    [Activities.ActivityChildSlot("Steps", "steps", "Steps", Activities.ActivityChildSlotCardinalities.Single)]
    public sealed class ObserveOutcomesActivity : Activities.CompositeActivity<JsonElement>
    {
        public override void Execute(Activities.CompositeContext context) => context.Schedule(context.Children("Steps").Single());

        public override void OnChildCompleted(Activities.CompositeContext context, Activities.ChildCompleted child) =>
            context.Complete("Done", JsonSerializer.SerializeToElement(new
            {
                selection = string.Join("|", child.Outcomes ?? [child.Outcome]),
                faulted = child.Faulted
            }));
    }

    [Activities.Activity(TryFirst), Activities.Version("1.0.0"), Activities.ActivityOutcome("Done"), Activities.ActivityOutcome("Exhausted")]
    [Activities.ActivityChildSlot("Attempts", "attempts", "Attempts", Activities.ActivityChildSlotCardinalities.Many)]
    public sealed class TryInOrderActivity : Activities.CompositeActivity<JsonElement>
    {
        public override void Execute(Activities.CompositeContext context) => Attempt(context, 0);

        public override void OnChildCompleted(Activities.CompositeContext context, Activities.ChildCompleted child) =>
            context.Complete("Done", JsonSerializer.SerializeToElement(new { heard = child.Outcome }));

        public override void OnChildFaulted(Activities.CompositeContext context, Activities.ChildFaulted child) =>
            Attempt(context, context.GetState<Progress>()!.Index);

        private static void Attempt(Activities.CompositeContext context, int index)
        {
            var attempts = context.Children("Attempts");
            if (index >= attempts.Count)
            {
                context.Complete("Exhausted");
                return;
            }
            context.SetState(new Progress(index + 1));
            context.Schedule(attempts[index]);
        }
    }

    private sealed record RetryProgress(bool Prepared);

    [Activities.Activity(RetryOnce), Activities.Version("1.0.0"), Activities.ActivityOutcome("Done")]
    [Activities.ActivityChildSlot("Child", "child", "Child", Activities.ActivityChildSlotCardinalities.Single)]
    public sealed class RetryOnceActivity : Activities.CompositeActivity<JsonElement>
    {
        public override void Execute(Activities.CompositeContext context)
        {
            context.SetState(new RetryProgress(false));
            context.Schedule(context.Children("Child").Single(), "retained-child");
        }

        public override JsonElement? PrepareRetry(JsonElement? state, Activities.ChildActivation child) =>
            state is { } stored && !stored.GetProperty("prepared").GetBoolean() &&
            child is { Child: "child", Tag: "retained-child" }
                ? JsonSerializer.SerializeToElement(new { prepared = true })
                : null;

        public override void OnChildCompleted(Activities.CompositeContext context, Activities.ChildCompleted child) =>
            context.Complete("Done", JsonSerializer.SerializeToElement(new { prepared = context.GetState<RetryProgress>()!.Prepared }));
    }

    private sealed record MigrationProgress(int Index, bool Migrated);

    [Activities.Activity(MigrateTail), Activities.Version("1.0.0")]
    [Activities.ActivityStructure("tests.migrate-tail.structure", "1.0.0")]
    [Activities.ActivityChildSlot("Steps", "steps", "Steps", Activities.ActivityChildSlotCardinalities.Many)]
    public sealed class MigrateTailActivity : Activities.CompositeActivity
    {
        public override void Execute(Activities.CompositeContext context) => Next(context, new MigrationProgress(0, false));

        public override void OnChildCompleted(Activities.CompositeContext context, Activities.ChildCompleted child) =>
            Next(context, context.GetState<MigrationProgress>()!);

        public override Activities.StructureMigration MigrateStructure(Activities.StructureMove move)
        {
            var index = move.State!.Value.GetProperty("index").GetInt32();
            var before = move.From<MigrationStructure>()!.Steps;
            var after = move.To<MigrationStructure>()!.Steps;
            if (after.Count < index || !before.Take(index).SequenceEqual(after.Take(index)))
                return new(null, new Activities.ActivityFault("tests.changed-prefix", "The active prefix changed."));
            return new(JsonSerializer.SerializeToElement(new { index, migrated = true }));
        }

        private sealed record MigrationStructure(IReadOnlyList<string> Steps);

        private static void Next(Activities.CompositeContext context, MigrationProgress progress)
        {
            var steps = context.Children("Steps");
            if (progress.Index == steps.Count)
            {
                context.Complete();
                return;
            }
            context.SetState(progress with { Index = progress.Index + 1 });
            context.Schedule(steps[progress.Index]);
        }
    }

    [Activities.Activity(Repeat), Activities.Version("1.0.0")]
    [Activities.ActivityStructure("tests.repeat.structure", "1.0.0")]
    [Activities.ActivityChildSlot("Body", "body", "Body", Activities.ActivityChildSlotCardinalities.Single)]
    public sealed class RepeatActivity : Activities.CompositeActivity
    {
        [Activities.ActivityInput] public int Times { get; set; }

        public override void Execute(Activities.CompositeContext context) => Pass(context, 0);

        public override void OnChildCompleted(Activities.CompositeContext context, Activities.ChildCompleted child) =>
            Pass(context, context.GetState<Progress>()!.Index);

        public override string? IterationOf(JsonElement? state, Activities.ChildActivation child) => child.Tag;

        private void Pass(Activities.CompositeContext context, int pass)
        {
            if (pass >= Times)
            {
                context.Complete();
                return;
            }
            context.SetState(new Progress(pass + 1));
            context.Schedule(context.Children("Body")[0], pass.ToString(System.Globalization.CultureInfo.InvariantCulture),
                new Dictionary<string, JsonElement> { ["pass"] = JsonSerializer.SerializeToElement(pass) });
        }
    }

    private sealed record PickStructure(string Choose);

    [Activities.Activity(Pick), Activities.Version("1.0.0"), Activities.ActivityStructure("tests.pick.structure", "1.0.0")]
    [Activities.ActivityChildSlot("Options", "options", "Options", Activities.ActivityChildSlotCardinalities.Many)]
    public sealed class PickActivity : Activities.CompositeActivity
    {
        public override IReadOnlyList<string> StartChildren(JsonElement? structure) =>
            structure is { } value ? [value.GetProperty("choose").GetString()!] : [];

        public override void Execute(Activities.CompositeContext context) =>
            context.Schedule(context.Children("Options").Single(child => child == context.Structure<PickStructure>()!.Choose));

        public override void OnChildCompleted(Activities.CompositeContext context, Activities.ChildCompleted child) => context.Complete();
    }

    [Activities.Activity(FirstWins), Activities.Version("1.0.0")]
    [Activities.ActivityChildSlot("Branches", "branches", "Branches", Activities.ActivityChildSlotCardinalities.Many)]
    public sealed class FirstWinsActivity : Activities.CompositeActivity
    {
        public override void Execute(Activities.CompositeContext context)
        {
            foreach (var branch in context.Children("Branches")) context.Schedule(branch);
        }

        public override void OnChildCompleted(Activities.CompositeContext context, Activities.ChildCompleted child)
        {
            foreach (var running in context.Running) context.Cancel(running.Activation);
            context.Complete();
        }
    }

    [Activities.Activity(Stall), Activities.Version("1.0.0")]
    [Activities.ActivityChildSlot("Steps", "steps", "Steps", Activities.ActivityChildSlotCardinalities.Many)]
    public sealed class StallActivity : Activities.CompositeActivity
    {
        public override void Execute(Activities.CompositeContext context) { }
        public override void OnChildCompleted(Activities.CompositeContext context, Activities.ChildCompleted child) { }
    }

    [Activities.Activity(Throw), Activities.Version("1.0.0")]
    [Activities.ActivityChildSlot("Steps", "steps", "Steps", Activities.ActivityChildSlotCardinalities.Many)]
    public sealed class ThrowActivity : Activities.CompositeActivity
    {
        public override void Execute(Activities.CompositeContext context)
        {
            context.Schedule(context.Children("Steps")[0]);
            throw new InvalidOperationException("The composite broke after scheduling.");
        }

        public override void OnChildCompleted(Activities.CompositeContext context, Activities.ChildCompleted child) => context.Complete();
    }

    [Activities.Activity(Undeclared), Activities.Version("1.0.0"), Activities.ActivityOutcome("Done")]
    [Activities.ActivityChildSlot("Steps", "steps", "Steps", Activities.ActivityChildSlotCardinalities.Many)]
    public sealed class UndeclaredActivity : Activities.CompositeActivity
    {
        public override void Execute(Activities.CompositeContext context) => context.Complete("Nope");
        public override void OnChildCompleted(Activities.CompositeContext context, Activities.ChildCompleted child) { }
    }

    [Activities.Activity(UndeclaredResult), Activities.Version("1.0.0")]
    [Activities.ActivityChildSlot("Steps", "steps", "Steps", Activities.ActivityChildSlotCardinalities.Many)]
    public sealed class UndeclaredResultActivity : Activities.CompositeActivity
    {
        public override void Execute(Activities.CompositeContext context) => context.Complete(result: JsonSerializer.SerializeToElement(1));
        public override void OnChildCompleted(Activities.CompositeContext context, Activities.ChildCompleted child) { }
    }

    private sealed record Counter(int Count);

    [Activities.Activity(Versioned), Activities.Version("1.0.0")]
    [Activities.ActivityChildSlot("Steps", "steps", "Steps", Activities.ActivityChildSlotCardinalities.Many)]
    public sealed class VersionedActivity : Activities.CompositeActivity<JsonElement>
    {
        public override int StateVersion => 2;

        public override void Execute(Activities.CompositeContext context)
        {
            context.SetState(new Counter(0));
            context.Schedule(context.Children("Steps")[0]);
        }

        public override void OnChildCompleted(Activities.CompositeContext context, Activities.ChildCompleted child)
        {
            context.Complete("Done", JsonSerializer.SerializeToElement(new { count = context.GetState<Counter>()!.Count.ToString(System.Globalization.CultureInfo.InvariantCulture) }));
        }

        // Version 1 counted from zero; version 2 counts from one.
        public override JsonElement MigrateState(int fromVersion, JsonElement state) => fromVersion == 1
            ? JsonSerializer.SerializeToElement(new { count = state.GetProperty("count").GetInt32() + 1 })
            : base.MigrateState(fromVersion, state);
    }

    [Activities.Activity(Outside), Activities.Version("1.0.0")]
    [Activities.ActivityChildSlot("Steps", "steps", "Steps", Activities.ActivityChildSlotCardinalities.Many)]
    public sealed class OutsideActivity : Activities.CompositeActivity
    {
        [Activities.ActivityInput(IsCredential = true)] public string? ApiKey { get; set; }

        public override void Execute(Activities.CompositeContext context) => context.Complete();
        public override void OnChildCompleted(Activities.CompositeContext context, Activities.ChildCompleted child) { }
    }

    [Activities.Activity(Stranger), Activities.Version("1.0.0")]
    [Activities.ActivityChildSlot("Steps", "steps", "Steps", Activities.ActivityChildSlotCardinalities.Many)]
    public sealed class StrangerActivity : Activities.CompositeActivity
    {
        public override void Execute(Activities.CompositeContext context) => context.Schedule("not-a-child");
        public override void OnChildCompleted(Activities.CompositeContext context, Activities.ChildCompleted child) => context.Complete();
    }

    [Activities.Activity(Canceller), Activities.Version("1.0.0")]
    [Activities.ActivityChildSlot("Steps", "steps", "Steps", Activities.ActivityChildSlotCardinalities.Many)]
    public sealed class CancellerActivity : Activities.CompositeActivity
    {
        public override void Execute(Activities.CompositeContext context) => context.Cancel("not-an-activation");
        public override void OnChildCompleted(Activities.CompositeContext context, Activities.ChildCompleted child) => context.Complete();
    }

    [Activities.Activity(Recorder), Activities.Version("1.0.0")]
    [Activities.ActivityChildSlot("Steps", "steps", "Steps", Activities.ActivityChildSlotCardinalities.Many)]
    public sealed class RecorderActivity : Activities.CompositeActivity
    {
        [Activities.ActivityInput] public bool WriteText { get; set; }

        public override void Execute(Activities.CompositeContext context)
        {
            if (!WriteText)
            {
                context.Record(JsonSerializer.SerializeToElement(new { line = 1 }));
                return;
            }

            context.Record(JsonSerializer.SerializeToElement($"j:{context.ActivationId}:pretend"));
            context.Complete();
        }

        public override void OnChildCompleted(Activities.CompositeContext context, Activities.ChildCompleted child) => context.Complete();
    }

    [Activities.Activity(Faulter), Activities.Version("1.0.0")]
    [Activities.ActivityChildSlot("Steps", "steps", "Steps", Activities.ActivityChildSlotCardinalities.Many)]
    public sealed class FaulterActivity : Activities.CompositeActivity
    {
        public override void Execute(Activities.CompositeContext context)
        {
            context.Schedule(context.Children("Steps")[0]);
            context.Fault(new Activities.ActivityFault("tests.faulter", "The composite gave up."));
        }

        public override void OnChildCompleted(Activities.CompositeContext context, Activities.ChildCompleted child) => context.Complete();
    }

    [Activities.Activity(Connected), Activities.Version("1.0.0")]
    [Activities.ActivityChildSlot("Steps", "steps", "Steps", Activities.ActivityChildSlotCardinalities.Many)]
    public sealed class ConnectedActivity : Activities.CompositeActivity
    {
        [Activities.ActivityInput, Activities.ActivityConnection(ConnectionType = "sql")] public string? Database { get; set; }

        public override void Execute(Activities.CompositeContext context) => context.Complete();
        public override void OnChildCompleted(Activities.CompositeContext context, Activities.ChildCompleted child) { }
    }

    private sealed record Read(string? Text);

    [Activities.Activity(Finisher), Activities.Version("1.0.0")]
    [Activities.ActivityChildSlot("Steps", "steps", "Steps", Activities.ActivityChildSlotCardinalities.Many)]
    public sealed class FinisherActivity : Activities.CompositeActivity
    {
        public override void Execute(Activities.CompositeContext context)
        {
            context.Complete();
            throw new InvalidOperationException("Bookkeeping after completing broke.");
        }

        public override void OnChildCompleted(Activities.CompositeContext context, Activities.ChildCompleted child) { }
    }

    [Activities.Activity(Reader), Activities.Version("1.0.0")]
    [Activities.ActivityChildSlot("Steps", "steps", "Steps", Activities.ActivityChildSlotCardinalities.Many)]
    public sealed class ReaderActivity : Activities.CompositeActivity<JsonElement>
    {
        // Declared, but read on demand through the context rather than set before the callback.
        [Activities.ActivityInput] public string? Late => null;

        public override void Execute(Activities.CompositeContext context)
        {
            context.Schedule(context.Children("Steps")[0]);
            context.SetState(new Read(context.Input("Late")?.GetString()));
        }

        public override void OnChildCompleted(Activities.CompositeContext context, Activities.ChildCompleted child) =>
            context.Complete("Done", JsonSerializer.SerializeToElement(new { text = context.GetState<Read>()!.Text }));
    }

    [Activities.Activity(Leaf), Activities.Version("1.0.0")]
    public sealed class LeafActivity : Activities.Activity<string>
    {
        protected override ValueTask<Activities.ActivityTransition> ExecuteAsync(Activities.ActivityExecutionContext context) =>
            ValueTask.FromResult(Complete("leaf"));
    }

    [Elsa.Activities.Runtime.Core.Attributes.Activity("Tests.OldComposite")]
    [Elsa.Activities.Runtime.Core.Attributes.ActivityStructure("tests.old.structure", "1.0.0")]
    public sealed class OldContractComposite : Elsa.Activities.Runtime.Core.Models.Activity<string>
    {
        protected override ValueTask<Elsa.Activities.Runtime.Core.Models.ActivityTransition<string>> ExecuteAsync(
            Elsa.Activities.Runtime.Core.Models.ActivityExecutionContext context) =>
            throw new NotSupportedException();
    }
}
