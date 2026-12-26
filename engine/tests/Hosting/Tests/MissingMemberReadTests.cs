using Elsa.Workflows.Engine.Serving;
using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Primitives.Models;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static Elsa.Workflows.Engine.Hosting.TestSupport.Compiled;
using Contract = Elsa.Workflows.Engine.Contracts;
using Declared = Elsa.Activities;
using Native = Elsa.Workflows.Engine.Model;

namespace Elsa.Workflows.Engine.Hosting.Tests;

/// <summary>
/// A picked member the value does not have fails the step that reads it, naming the member (#6949; spec 1215, binding
/// contract section 4). Only an input that is optional and accepts null reads it as null.
/// </summary>
public sealed class MissingMemberReadTests
{
    private const string Order = """{"customerId":"cust-7","note":null,"customer":{"name":"Ada"},"lines":[{"sku":"A1"}]}""";

    [Fact]
    public async Task A_member_the_value_has_is_read()
    {
        var turn = await ReadIntoOutput(RequestMember("value", "order", "customer", "name"));

        Assert.Equal(Contract.ActorStatus.Finished, turn.Status);
        Assert.Equal("Ada", turn.Output!["picked"]!.GetValue<string>());
    }

    [Theory]
    [InlineData("VF-SEL-001", "'customerid'", "customerid")]                  // names match exactly
    [InlineData("VF-SEL-001", "'city'", "customer", "city")]
    [InlineData("VF-SEL-001", "'address'", "address", "city")]                // the first name that is missing
    [InlineData("VF-SEL-003", "'customerId' is a string", "customerId", "x")]
    [InlineData("VF-SEL-003", "'lines' is a list", "lines", "sku")]
    public async Task A_member_the_value_does_not_have_fails_the_run_and_is_named(string code, string named, params string[] segments)
    {
        var turn = await ReadIntoOutput(RequestMember("value", "order", segments));

        AssertFailed(turn, code, "Node 'output'", "workflow input 'order'", $"'{string.Join('.', segments)}'", named);
    }

    [Fact]
    public async Task A_missing_member_of_a_variable_fails_the_run()
    {
        var workflow = InstalledActivityTests.MapInstalled(Executable(Sequence("root",
            Set("set", "v-order", Request("value", "order")),
            SetOutput("output", "picked", VariableMember("value", "v-order", "customerid"))), Variable("v-order", "current")));

        AssertFailed(await NativeTurn.StartAsync(workflow, input: Input()), "VF-SEL-001", "variable 'current'", "'customerid'");
    }

    [Fact]
    public async Task A_missing_member_of_a_result_fails_the_run()
    {
        var workflow = InstalledActivityTests.MapInstalled(Executable(Sequence("root", InstalledActivityTests.Installed("producer"),
            SetOutput("output", "picked", ResultMember("value", "producer", "Customer", "nam")))));

        var turn = await NativeTurn.StartAsync(workflow, Answering(new() { ["customer"] = new JsonObject { ["name"] = "Ada" } }, []));

        AssertFailed(turn, "VF-SEL-001", "result of 'producer'", "'nam'");
        // Where the run is read, both steps are shown by name (#6959): the kernel's own wording is what that reads.
        var shown = Elsa.Workflows.Runtime.Api.IncidentStepNames.Show(turn.Output!["Message"]!.GetValue<string>(),
            new Dictionary<string, string> { ["output"] = "Report", ["producer"] = "Look up" });
        Assert.StartsWith("Node 'Report' (output)", shown, StringComparison.Ordinal);
        Assert.Contains("the result of 'Look up' (producer)", shown, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false, true, true)]
    [InlineData(true, true, false)]
    [InlineData(false, false, false)]
    public async Task Only_an_optional_input_that_accepts_null_reads_a_missing_member_as_null(bool required, bool nullable, bool accepted)
    {
        var received = new List<JsonObject>();
        var workflow = InstalledActivityTests.MapInstalled(Executable(Sequence("root", Reader(required, nullable, "customerid"))));

        var turn = await NativeTurn.StartAsync(workflow, Answering([], received), Input());

        if (!accepted)
        {
            AssertFailed(turn, "VF-SEL-001", "input 'customerId'", "'customerid'");
            Assert.Empty(received);     // the activity never ran
            return;
        }
        Assert.Equal(Contract.ActorStatus.Finished, turn.Status);
        Assert.Null(Assert.Single(received)["customerId"]);
    }

    [Theory]
    [InlineData("customerId", "x")]
    [InlineData("lines", "sku")]
    public async Task A_value_without_members_fails_even_an_optional_input_that_accepts_null(params string[] segments)
    {
        var received = new List<JsonObject>();
        var workflow = InstalledActivityTests.MapInstalled(Executable(Sequence("root", Reader(required: false, nullable: true, segments))));

        AssertFailed(await NativeTurn.StartAsync(workflow, Answering([], received), Input()), "VF-SEL-003");
        Assert.Empty(received);
    }

    [Theory]
    [InlineData("note")]
    [InlineData("note", "text")]        // a null before the last name stops the read there
    public async Task A_null_member_is_read_as_null(params string[] segments)
    {
        var turn = await ReadIntoOutput(RequestMember("value", "order", segments));

        Assert.Equal(Contract.ActorStatus.Finished, turn.Status);
        Assert.Null(turn.Output?["picked"]);
    }

    [Fact]
    public async Task A_member_of_a_source_without_a_value_is_read_as_null()
    {
        // A producer that did not run, and a variable nothing set, keep the meaning a whole-value read gives them.
        var workflow = InstalledActivityTests.MapInstalled(Executable(Sequence("root",
            SetOutput("output", "picked", VariableMember("value", "v-order", "customerId"))), Variable("v-order", "current")));

        Assert.Equal(Contract.ActorStatus.Finished, (await NativeTurn.StartAsync(workflow)).Status);
    }

    [Theory]
    [InlineData(nameof(NoteActivity.Note), true)]
    [InlineData(nameof(NoteActivity.Title), false)]
    public async Task A_registered_activitys_own_declaration_says_whether_a_missing_member_reads_as_null(string input, bool accepted)
    {
        // An activity registered with AddActivity pins no contract on its node; its registration declares the inputs.
        RuntimeInputBinding[] inputs = input == nameof(NoteActivity.Title)
            ? [RequestMember(input, "order", "customerid")]
            : [Literal(nameof(NoteActivity.Title), "kept", "String"), RequestMember(input, "order", "customerid")];
        var (model, workflow, received) = Registered(Executable(Sequence("root",
            Node("leaf", NoteType, inputs, descriptorType: Declared.ActivityRegistry.CatalogConsumer))));

        var turn = await NativeTurn.StartAsync(model, workflow, Input());

        if (!accepted)
        {
            AssertFailed(turn, "VF-SEL-001", "Node 'leaf', input 'Title'");
            Assert.Empty(received);
            return;
        }
        Assert.True(turn.Status == Contract.ActorStatus.Finished, turn.Output?.ToJsonString());
        Assert.Null(Assert.Single(received)[input]);
    }

    [Theory]
    [InlineData("""{"state":"shipped"}""")]
    [InlineData("\"shipped\"")]
    public async Task A_waiting_step_resumes_after_the_value_it_read_is_replaced(string replacement)
    {
        // The step read the member when it started. A branch beside it gives the variable another shape while it waits.
        var wait = Node("wait", Types.Event, [Literal("EventName", "approved", "String"), VariableMember("CorrelationId", "v-order", "customerId")]);
        var replace = Set("replace", "v-order", Literal("value", JsonSerializer.Deserialize<JsonElement>(replacement)));
        var workflow = InstalledActivityTests.MapInstalled(Executable(Sequence("root", Set("set", "v-order", Request("value", "order")),
            Node("branches", Types.Parallel,
                structure: Structure("elsa.parallel.structure", new
                {
                    branches = new[] { new { name = "first", activity = "wait" }, new { name = "second", activity = "replace" } }
                }),
                slots: [Slot("Parallel.Branch[first]", wait), Slot("Parallel.Branch[second]", replace)])), Variable("v-order", "current")));
        var model = new Native.NativeExecutionModel(new Native.WorkflowRegistry().Add(workflow), new FixtureNativeOptions());
        var waiting = await NativeTurn.StartAsync(model, workflow, Input());
        Assert.True(waiting.Status == Contract.ActorStatus.Running, waiting.Output?.ToJsonString());

        var resumed = await waiting.DeliverAsync(model, Resume("approved"));

        Assert.True(resumed.Status == Contract.ActorStatus.Finished, resumed.Output?.ToJsonString());
    }

    [Theory]
    [InlineData("""{"state":"shipped"}""")]
    [InlineData("\"shipped\"")]
    public async Task An_installed_waiting_step_resumes_with_the_required_input_it_started_with(string replacement)
    {
        // #6955: the installed Event read its required name from the variable when it started. A branch beside it gives
        // the variable another shape while it waits. The step resumes with the inputs it started with (spec 1215,
        // binding contract section 4 step 8), so it finishes under the name it read.
        var services = new ServiceCollection();
        new Elsa.Activities.Primitives.ActivitiesPrimitivesFeature().ConfigureServices(services);
        Declared.ActivityServiceCollectionExtensions.AddActivityRegistry(services);       // the registry of the Event's keys, as the host adds it
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var installed = scope.ServiceProvider.GetServices<Declared.ActivityRegistration>().ToArray();
        var registry = new KernelActivityRegistry(
            [.. FixtureActivityRegistry(KernelHostCapabilities.All).All.Where(fixture => installed.All(item => item.Descriptor.Type != fixture.Descriptor.Type)), .. installed], [], InstalledServices());
        var wait = Node("wait", Types.Event, [VariableMember("EventName", "v-order", "customerId"), Literal("CanStartWorkflow", false, "Boolean")]);
        var replace = Set("replace", "v-order", Literal("value", JsonSerializer.Deserialize<JsonElement>(replacement)));
        var executable = Executable(Sequence("root", Set("set", "v-order", Request("value", "order")),
            Node("branches", Types.Parallel,
                structure: Structure("elsa.parallel.structure", new
                {
                    branches = new[] { new { name = "first", activity = "wait" }, new { name = "second", activity = "replace" } }
                }),
                slots: [Slot("Parallel.Branch[first]", wait), Slot("Parallel.Branch[second]", replace)]),
            SetOutput("output", "received", Result("value", "wait", "Result"))), Variable("v-order", "current"));
        var workflow = NativeExecutableMapper.Map(executable, KernelHostCapabilities.All, definition: null, activityRegistry: registry);
        Assert.Equal(typeof(Native.RegisteredLeaf), workflow.Nodes["wait"].Type);
        var invoker = new RegisteredLeafInvocation();
        var model = new Native.NativeExecutionModel(new Native.WorkflowRegistry().Add(workflow), new FixtureNativeOptions
        {
            RunRegisteredLeaf = (call, token) => invoker.RunAsync(scope.ServiceProvider, call, token)
        });
        var waiting = await NativeTurn.StartAsync(model, workflow, Input());
        Assert.True(waiting.Status == Contract.ActorStatus.Running, waiting.Output?.ToJsonString());
        var subscription = Assert.Single(waiting.Subscribed);
        Assert.Equal(JsonNode.Parse(replacement)!.ToJsonString(), waiting.Native.Variables["current"]?.ToJsonString());   // replaced while it waits

        var resumed = await waiting.DeliverAsync(model, new Contract.Message("delivery", Contract.Kinds.Event, "null", null,
            new Contract.EventDelivered(subscription.Key, "event-1", subscription.Wait)));

        // Inputs read again would fault here: the name would be null (VF-ACT-004).
        Assert.True(resumed.Status == Contract.ActorStatus.Finished, resumed.Output?.ToJsonString());
        Assert.Contains("\"cust-7\"", resumed.Output!["received"]!.ToJsonString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_missing_member_of_a_container_variable_names_the_variable_as_its_author_did()
    {
        // The Sequence declares the variable; its key and its name differ, and the engine keeps it under a third (#6959).
        var structure = Structure("elsa.sequence.structure", new { activities = new[] { "output" } }) with
        {
            ScopeDeclarations = [Variable("v-local", "shipment", new { state = "packed" })]
        };
        var root = Node("scope", Types.Sequence, structure: structure,
            slots: [Slot("Sequence.Activities", SetOutput("output", "picked", ScopedVariableMember("value", "v-local", "scope", "carrier")))]);
        var (model, workflow, _) = Registered(Executable(root));

        var turn = await NativeTurn.StartAsync(model, workflow, Input());

        AssertFailed(turn, "VF-SEL-001", "Node 'output'", "variable 'shipment'", "'carrier'");
        var message = turn.Output!["Message"]!.GetValue<string>();
        Assert.DoesNotContain("v-local", message, StringComparison.Ordinal);
        Assert.DoesNotContain("@container", message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_composite_reads_its_input_anew_at_each_callback_so_a_member_missing_by_then_fails_the_run()
    {
        // ADR 0101: a composite's inputs are evaluated at each callback, as a While's condition is before each pass.
        var root = Node("loop", LoopType, [VariableMember(nameof(LoopActivity.Again), "v-order", "again")],
            slots: [Slot("Body", Set("replace", "v-order", Literal("value", new { state = "shipped" })))],
            descriptorType: Declared.ActivityRegistry.CatalogConsumer);
        var (model, workflow, _) = Registered(Executable(root, Variable("v-order", "current", new { again = true })));

        AssertFailed(await NativeTurn.StartAsync(model, workflow), "VF-SEL-001", "Node 'loop', input 'Again'", "variable 'current'", "'again'");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_reusable_activity_is_refused_before_it_starts_and_its_input_is_named(bool inExpression)
    {
        Native.Binding member = new Native.VariableBinding("input", "order") { Member = new("total") };
        if (inExpression) member = new Native.HostExpressionBinding("JavaScript", "total * 2", [new("total", member)]);
        var workflow = new Native.Workflow("placing", Native.Wf.GraphActivity("placed",
            new Native.GraphBoundary { Inputs = [new("Total")], Outputs = [new("placed")] }, Native.Wf.SetOutput("body", "placed", true), ("Total", member)));

        var turn = await NativeTurn.StartAsync(workflow, input: Input());

        AssertFailed(turn, "VF-SEL-001", "Node 'placed', input 'Total'");
        AssertNotStarted(turn);     // refused before it started, as any other step is
    }

    [Fact]
    public async Task A_reusable_activitys_default_that_does_not_evaluate_names_its_input()
    {
        // A default sees the inputs given before it.
        var boundary = new Native.GraphBoundary { Inputs = [new("Order"), new("Total", Default: new Native.VariableBinding("Order") { Member = new("total") })], Outputs = [new("placed")] };
        var workflow = new Native.Workflow("placing", Native.Wf.GraphActivity("placed", boundary,
            Native.Wf.SetOutput("body", "placed", true), ("Order", new Native.VariableBinding("input", "order"))));

        var turn = await NativeTurn.StartAsync(workflow, input: Input());

        AssertFailed(turn, "VF-SEL-001", "Node 'placed', input default 'Total'");
        AssertNotStarted(turn);
    }

    [Fact]
    public async Task A_composite_whose_input_misses_its_member_is_refused_before_it_starts()
    {
        var root = Node("loop", LoopType, [VariableMember(nameof(LoopActivity.Again), "v-order", "again")],
            slots: [Slot("Body", Set("replace", "v-order", Literal("value", true)))], descriptorType: Declared.ActivityRegistry.CatalogConsumer);
        var (model, workflow, _) = Registered(Executable(root, Variable("v-order", "current", new { state = "shipped" })));

        var turn = await NativeTurn.StartAsync(model, workflow);

        AssertFailed(turn, "VF-SEL-001", "Node 'loop', input 'Again'");
        AssertNotStarted(turn);
    }

    [Fact]
    public async Task A_do_reads_its_condition_after_the_body_that_fills_the_member()
    {
        var root = Node("loop", Types.Do, [VariableMember("Condition", "v-order", "again")], Structure("elsa.do.structure", new { body = "fill" }),
            [Slot("Do.Body", Set("fill", "v-order", Literal("value", new { again = false })))], descriptorType: Declared.ActivityRegistry.CatalogConsumer);
        var (model, workflow, _) = Registered(Executable(root, Variable("v-order", "current", new { state = "new" })));

        var turn = await NativeTurn.StartAsync(model, workflow);

        Assert.True(turn.Status == Contract.ActorStatus.Finished, turn.Output?.ToJsonString());
        Assert.Contains(turn.Recorded, entry => entry.ToString() == "b:f1:loop:");
    }

    [Fact]
    public async Task A_switch_does_not_read_the_member_of_a_case_after_the_one_that_matched()
    {
        var structure = Structure("elsa.switch.structure", new
        {
            cases = new[] { new { match = "Paid", activity = (string?)null, conditionInputKey = "first" }, new { match = "Refunded", activity = (string?)null, conditionInputKey = "second" } },
            @default = (string?)null,
            mode = (string?)null
        }, "2.0.0");
        var root = Node("switch", Types.Switch, [VariableMember("first", "v-order", "paid"), VariableMember("second", "v-order", "refunded")],
            structure, descriptorType: Declared.ActivityRegistry.CatalogConsumer, version: "4.2.0");
        var (model, workflow, _) = Registered(Executable(root, Variable("v-order", "current", new { paid = true })));

        var turn = await NativeTurn.StartAsync(model, workflow);

        Assert.True(turn.Status == Contract.ActorStatus.Finished, turn.Output?.ToJsonString());
    }

    [Fact]
    public async Task A_member_is_matched_exactly_in_an_object_that_ignores_case()
    {
        // The host's composite runner serializes with options whose objects look names up ignoring case.
        var order = JsonNode.Parse(Order, new JsonNodeOptions { PropertyNameCaseInsensitive = true });
        Task<NativeTurn> Read(string member) => NativeTurn.StartAsync(new Native.Workflow("reading",
            Native.Wf.SetOutput("output", "picked", new Native.VariableBinding("order") { Member = new(member) }),
            new Dictionary<string, JsonNode?> { ["order"] = order!.DeepClone() }));

        Assert.Equal("cust-7", (await Read("customerId")).Output!["picked"]!.GetValue<string>());
        AssertFailed(await Read("customerid"), "VF-SEL-001", "'customerid'");
    }

    [Fact]
    public async Task A_variable_is_named_as_its_author_named_it()
    {
        // The engine keeps a variable whose name starts with @ under another one.
        var workflow = InstalledActivityTests.MapInstalled(Executable(Sequence("root", SetOutput("output", "picked", VariableMember("value", "v-order", "customerid"))),
            Variable("v-order", "@order", new { customerId = "cust-7" })));

        AssertFailed(await NativeTurn.StartAsync(workflow), "VF-SEL-001", "variable '@order'");
    }

    [Theory]
    [InlineData("routeData", "orderId")]
    [InlineData("headers", "X-Order")]
    public async Task A_request_key_the_kernel_keeps_in_lower_case_is_found_as_it_was_declared(string member, string key)
    {
        var workflow = InstalledActivityTests.MapInstalled(Executable(Sequence("root",
            Node("http", Types.HttpEndpoint, [Literal("Path", "orders/{orderId}", "String"), Literal("CanStartWorkflow", true, "Boolean")]),
            SetOutput("output", "picked", ResultMember("value", "http", "Request", member, key)))));
        var request = new JsonObject
        {
            ["method"] = "GET",
            ["path"] = "/workflows/orders/42",
            ["headers"] = new JsonObject { ["X-Order"] = "42" },
            ["routeValues"] = new JsonObject { ["orderId"] = "42" }
        };

        var turn = await NativeTurn.StartAsync(new Native.NativeExecutionModel(new Native.WorkflowRegistry().Add(workflow), new FixtureNativeOptions()), workflow,
            triggerNode: "http", trigger: request);

        Assert.True(turn.Status == Contract.ActorStatus.Finished, turn.Output?.ToJsonString());
        Assert.Contains("42", turn.Output!["picked"]!.ToJsonString(), StringComparison.Ordinal);
    }

    private const string NoteType = "Tests.MissingMemberNote";
    private const string LoopType = "Tests.MissingMemberLoop";

    [Declared.Activity(NoteType), Declared.Version("1.0.0")]
    public sealed class NoteActivity : Declared.Activity<bool>
    {
        [Declared.ActivityInput] public required string Title { get; set; }
        [Declared.ActivityInput] public string? Note { get; set; }

        protected override ValueTask<Declared.ActivityTransition> ExecuteAsync(Declared.ActivityExecutionContext context) => new(Complete(true));
    }

    /// <summary>Runs its body again for as long as its input holds, read anew before each pass.</summary>
    [Declared.Activity(LoopType), Declared.Version("1.0.0")]
    [Declared.ActivityChildSlot("Body", "body", "Body", Declared.ActivityChildSlotCardinalities.Single)]
    public sealed class LoopActivity : Declared.CompositeActivity
    {
        [Declared.ActivityInput] public bool Again { get; set; }

        public override void Execute(Declared.CompositeContext context) => Pass(context);
        public override void OnChildCompleted(Declared.CompositeContext context, Declared.ChildCompleted child) => Pass(context);

        private void Pass(Declared.CompositeContext context)
        {
            if (Again) context.Schedule(context.Children("Body")[0]);
            else context.Complete();
        }
    }

    private static (Native.NativeExecutionModel Model, Native.Workflow Workflow, List<JsonObject> Received) Registered(WorkflowExecutable executable)
    {
        var services = new ServiceCollection();
        Declared.ActivityServiceCollectionExtensions.AddActivity<NoteActivity>(services);
        Declared.ActivityServiceCollectionExtensions.AddActivity<LoopActivity>(services);
        // The host's own Do and Switch, which read each condition when they need it; the fixture's stand-ins bind all inputs at once.
        // Its own Sequence, which declares variables.
        Declared.ActivityServiceCollectionExtensions.AddActivity<Elsa.Activities.Do.Activities.Do>(services);
        Declared.ActivityServiceCollectionExtensions.AddActivity<Elsa.Activities.Switch.Activities.Switch>(services);
        Declared.ActivityServiceCollectionExtensions.AddActivity<Elsa.Activities.Sequence.Activities.Sequence>(services);
        using var declared = services.BuildServiceProvider();
        using var scope = declared.CreateScope();
        Declared.ActivityRegistration[] installed = [.. scope.ServiceProvider.GetServices<Declared.ActivityRegistration>()];
        Declared.IActivityRegistry registry = new KernelActivityRegistry(
            [.. FixtureActivityRegistry(KernelHostCapabilities.All).All.Where(fixture => installed.All(item => item.Descriptor.Type != fixture.Descriptor.Type)), .. installed], [], InstalledServices());
        var workflow = NativeExecutableMapper.Map(executable, KernelHostCapabilities.All, definition: null, activityRegistry: registry);
        var received = new List<JsonObject>();
        return (new(new Native.WorkflowRegistry().Add(workflow), new FixtureNativeOptions
        {
            RunRegisteredLeaf = (call, _) =>
            {
                received.Add(call.Inputs);
                return ValueTask.FromResult(new Native.Transition(Native.TransitionKind.Complete, null, "Done"));
            },
            HostedComposites = new InstalledComposites(new ServiceCollection().AddSingleton(registry).BuildServiceProvider()
                .GetRequiredService<IServiceScopeFactory>())
        }), workflow, received);
    }

    private static Contract.Message Resume(string name) =>
        new($"resume-{name}", Native.NativeKinds.Resume, JsonSerializer.Serialize(new Native.ResumeStimulus(name)));

    private static JsonObject Input() => new() { ["order"] = JsonNode.Parse(Order) };

    private static Task<NativeTurn> ReadIntoOutput(RuntimeInputBinding binding) =>
        NativeTurn.StartAsync(InstalledActivityTests.MapInstalled(Executable(Sequence("root", SetOutput("output", "picked", binding)))), input: Input());

    private static void AssertFailed(NativeTurn turn, string code, params string[] named)
    {
        Assert.Equal(Contract.ActorStatus.Faulted, turn.Status);
        Assert.Equal(code, turn.SubStatus);
        var message = turn.Output!["Message"]!.GetValue<string>();
        Assert.All(named, part => Assert.Contains(part, message, StringComparison.Ordinal));
        Assert.DoesNotContain("cust-7", message, StringComparison.Ordinal);     // names only, never the value read
    }

    // The turn's journal holds "b:" for a step that started, and "f:" for one that faulted.
    private static void AssertNotStarted(NativeTurn turn)
    {
        var journal = turn.Recorded.Select(entry => entry.ToString()).ToArray();
        Assert.Contains(journal, entry => entry.StartsWith("f:", StringComparison.Ordinal));
        Assert.DoesNotContain(journal, entry => entry.StartsWith("b:", StringComparison.Ordinal));
    }

    private static FixtureNativeOptions Answering(JsonObject result, List<JsonObject> received) => new()
    {
        RunRegisteredLeaf = (call, _) =>
        {
            received.Add(call.Inputs);
            return ValueTask.FromResult(new Native.Transition(Native.TransitionKind.Complete, result, "Done"));
        }
    };

    /// <summary>An installed activity whose one input reads the order's member, under a contract with the given rules.</summary>
    private static ExecutableNode Reader(bool required, bool nullable, params string[] segments)
    {
        var installed = InstalledActivityTests.Installed("reader", RequestMember("customerId", "order", segments));
        var pinned = installed.ActivityContract!;
        var contract = new ActivityContract(pinned.ActivityTypeKey, pinned.ContractVersion, pinned.DescriptorKind, pinned.DescriptorPayload,
            [new ActivityInputContract("customerId", "CustomerId", new ValueTypeDescriptor("String"), required, nullable, hasDefault: false, null, ActivityValuePolicy.Default)],
            pinned.Result, pinned.Outcomes, pinned.Activation, pinned.SideEffectProfile);
        return new(installed.ExecutableNodeId, installed.AuthoredActivityId, installed.ActivityType, installed.ActivityTypeVersion, installed.Descriptor,
            installed.InputBindings, installed.OutputCaptures, installed.Metadata, installed.ExecutionPlacement, activityContract: contract);
    }
}
