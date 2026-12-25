using Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore;
using Elsa.Expressions.JavaScript.Core.Contracts;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa.Activities.Runtime.Core.Models;
using Elsa.ActorFoundation.Hosting;
using Elsa.Primitives.Models;
using Elsa.Workflows.Runtime.Core.Models;
using Kernel.Foundation.Sqlite;
using Kernel.Native;
using Kernel.WorkflowActor;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Xunit;
using static Elsa.Workflows.Runtime.KernelHost.Tests.Compiled;
using Contract = Kernel.Foundation.Contracts;
using Declared = Elsa.Activities;

namespace Elsa.Workflows.Runtime.KernelHost.Tests;

/// <summary>
/// Spec 1208 on a kernel host: the run half of the removed core's outcome tests, against the outcomes a step selects in
/// a flowchart. acme.check-stock asks a partner whether an item exists.
/// </summary>
public sealed class ExplicitOutcomesKernelTests
{
    private const string RegisteredChoice = "Tests.RegisteredChoice";
    private const string RegisteredBackgroundChoice = "Tests.RegisteredBackgroundChoice";

    [Fact]
    public async Task A_step_is_recorded_and_a_delay_starts_when_it_ran_within_its_turn()
    {
        var services = new ServiceCollection();
        Declared.ActivityServiceCollectionExtensions.AddActivity<RegisteredChoiceActivity>(services);
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var registry = new KernelActivityRegistry(
            [.. FixtureActivityRegistry(KernelHostCapabilities.All).All, .. provider.GetServices<Declared.ActivityRegistration>()], []);
        var workflow = NativeExecutableMapper.Map(Executable(Sequence("root", Choice("single"), SetOutput("after", "after", Literal("Value", true)),
                Node("delay", Types.Delay, [Literal("Duration", "00:00:05", "TimeSpan")]))),
            KernelHostCapabilities.All, definition: null, activityRegistry: registry);
        var clock = new FakeTimeProvider();
        var invoker = new RegisteredLeafInvocation();
        var turn = await NativeTurn.StartAsync(new NativeExecutionModel(new WorkflowRegistry().Add(workflow), new FixtureNativeOptions
        {
            UseStructuralJournal = true,
            StepClock = clock,
            RunRegisteredLeaf = (call, token) =>
            {
                clock.Advance(TimeSpan.FromSeconds(2));
                return invoker.RunAsync(scope.ServiceProvider, call, token);
            }
        }), workflow);

        Assert.Equal([0, 2_000], Times("choice"));
        Assert.Equal([2_000, 2_000], Times("after"));
        Assert.Equal([2_000], Times("delay"));
        Assert.Equal(NativeTurn.DefaultNow + 2_000 + 5_000, Assert.Single(((NativeState)turn.State).Waits.Values).Due);

        long[] Times(string node) => [.. turn.Recorded
            .Where(entry => entry.ValueKind == JsonValueKind.Object && entry.TryGetProperty("Node", out var path) && path.GetString() == node)
            .Select(entry => entry.GetProperty("At").GetInt64() - NativeTurn.DefaultNow)];
    }

    [Theory]
    [InlineData(false, "default", new[] { "Done" })]
    [InlineData(false, "single", new[] { "Approved" })]
    [InlineData(false, "ordered", new[] { "Audit", "Approved" })]
    [InlineData(false, "none", new string[0])]
    [InlineData(true, "ordered", new[] { "Audit", "Approved" })]
    [InlineData(true, "none", new string[0])]
    public async Task A_registered_leaf_preserves_its_outcome_selection(bool background, string shape, string[] expected)
    {
        var services = new ServiceCollection();
        if (background)
            Declared.ActivityServiceCollectionExtensions.AddActivity<RegisteredBackgroundChoiceActivity>(services);
        else
            Declared.ActivityServiceCollectionExtensions.AddActivity<RegisteredChoiceActivity>(services);
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var registry = new KernelActivityRegistry(
            [.. FixtureActivityRegistry(KernelHostCapabilities.All).All, .. provider.GetServices<Declared.ActivityRegistration>()], []);

        var leaf = Choice(shape, background);
        string[] ports = ["Done", "Approved", "Audit"];
        var targets = ports.Select(port => SetOutput(port, port, Literal("Value", true))).ToArray();
        var root = Node("chart", Types.Flowchart, structure: Structure("elsa.flowchart.structure", new
        {
            startNodeId = "choice",
            connections = ports.Select(port => new { source = new { nodeId = "choice", port }, target = new { nodeId = port } })
        }), slots: [Slot("Flowchart.Activities", [leaf, .. targets])]);
        var workflow = NativeExecutableMapper.Map(Executable(root), KernelHostCapabilities.All, definition: null, activityRegistry: registry);
        var invoker = new RegisteredLeafInvocation();
        var selections = new List<IReadOnlyList<string>>();
        var model = new NativeExecutionModel(new WorkflowRegistry().Add(workflow), new FixtureNativeOptions
        {
            RunRegisteredLeaf = async (call, token) =>
            {
                var transition = await invoker.RunAsync(scope.ServiceProvider, call, token);
                selections.Add(transition.Selection);
                return transition;
            }
        });

        var turn = await NativeTurn.StartAsync(model, workflow);
        if (background)
        {
            Assert.Single(turn.Jobs);
            turn = await turn.FinishJobsAsync(model);
        }
        else
            Assert.Empty(turn.Jobs);

        Assert.Equal(Contract.ActorStatus.Finished, turn.Status);
        Assert.Equal(expected, Assert.Single(selections));
        var routed = turn.Output?.AsObject().Select(member => member.Key) ?? [];
        Assert.Equal(expected.Order(StringComparer.Ordinal), routed.Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Shipped_sqlite_records_selected_outcomes_independently_of_assignment_capture(bool capture)
    {
        var services = new ServiceCollection();
        Declared.ActivityServiceCollectionExtensions.AddActivity<RegisteredChoiceActivity>(services);
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var registry = new KernelActivityRegistry(
            [.. FixtureActivityRegistry(KernelHostCapabilities.All).All, .. provider.GetServices<Declared.ActivityRegistration>()], []);
        var variable = new RuntimeVariableDeclaration("capture-key", "captureProbe", new("Int32"), Durable) { CaptureAssignments = true };
        var root = Sequence("root", Set("assign", variable.VariableKey, Literal("value", 42, "Int32")), Choice("ordered"));
        var workflow = NativeExecutableMapper.Map(Executable(root, variable), KernelHostCapabilities.All, definition: null, activityRegistry: registry);
        var invoker = new RegisteredLeafInvocation();
        var options = new FixtureNativeOptions
        {
            UseStructuralJournal = true,
            AssignmentCapture = capture ? new(64, 60_000, (_, _, shape) => shape == JsonValueKind.Number) : null,
            RunRegisteredLeaf = (call, token) => invoker.RunAsync(scope.ServiceProvider, call, token)
        };
        var model = new NativeExecutionModel(new WorkflowRegistry().Add(workflow), options);
        var tenant = EmbeddedTenant.Bind("default");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var token = timeout.Token;
        var directory = Directory.CreateTempSubdirectory("elsa-outcome-capture-");
        try
        {
            var foundation = new SqliteEmbeddedFoundation(Path.Combine(directory.FullName, "actor.db"), "outcome-capture", WorkflowActor.ActorType);
            await foundation.PrepareStoreAsync((connection, stop) => ActorFoundationMigrations.ApplySqliteAsync(connection, new(), stop), token);
            await using var owner = foundation.CreateHostedService(new WorkflowActor([model]), reason => throw new InvalidOperationException(reason));
            await owner.StartAsync(token);
            var reads = foundation.CreateReads();
            var runtime = new WorkflowRuntime(await foundation.OpenIngressAsync(token), reads);
            var started = await runtime.StartAsync(tenant, "start", NativeExecutionModel.Start(workflow), cancellationToken: token);
            var actor = Assert.IsType<Contract.ActorRef>(started.Actor);
            while (await reads.GetAsync(tenant, actor, token) is not { Header.Status: Contract.ActorStatus.Finished })
            {
                Assert.Null(owner.LastError);
                await Task.Delay(20, token);
            }

            await owner.StopAsync(token);
            var cold = foundation.CreateReads();
            var journal = Assert.IsAssignableFrom<Contract.IActorSequencedJournalReads>(cold);
            var page = Assert.IsType<Contract.ActorSequencedJournalPage>(await journal.ReadSequencedJournalAsync(tenant, actor, 0, null, 100, token));
            var completion = Assert.Single(page.Items.Select(entry => entry.Entry is { } json ? JsonNode.Parse(json) as JsonObject : null),
                entry => entry?["Node"]?.GetValue<string>() == "choice" && entry["Kind"]?.GetValue<int>() == (int)NativeJournalKind.Completed);
            Assert.Equal(new[] { "Audit", "Approved" }, completion!["OutcomeNames"]!.Deserialize<string[]>());

            var assignments = Assert.IsAssignableFrom<Contract.IActorAssignmentCapture>(cold);
            var retained = await assignments.ListAssignmentsAsync(tenant, actor, 0, 0, 10, token);
            if (capture)
            {
                var assignment = Assert.Single(retained);
                Assert.Equal(variable.VariableKey, assignment.Declaration);
                var payload = Assert.IsType<Contract.ActorAssignmentPayload>(await assignments.ReadAssignmentAsync(
                    tenant, actor, assignment.Revision, assignment.Ordinal, "capture-fixture", "outcome-check", token));
                Assert.Equal(42, JsonSerializer.Deserialize<int>(payload.Payload!));
            }
            else
                Assert.Empty(retained);
        }
        finally { directory.Delete(recursive: true); }
    }

    private static ExecutableNode Choice(string shape, bool background = false) =>
        new("choice", "choice", background ? RegisteredBackgroundChoice : RegisteredChoice, "1.0.0",
            new RuntimeActivityDescriptor(Declared.ActivityRegistry.CatalogConsumer, RuntimeActivityDescriptor.InitialSchemaVersion,
                JsonSerializer.SerializeToElement(new { })),
            new Dictionary<string, RuntimeInputBinding> { ["Shape"] = Literal("Shape", shape, "String") }, new Dictionary<string, string>(),
            background ? ActivityExecutionPlacement.Background : ActivityExecutionPlacement.Inline);

    public static IEnumerable<object[]> PublishedValueOutcomeCases() =>
        from mode in new[] { "optional", "declared Done", "empty", "explicit catch-all", "unconditional" }
        from typed in new[] { false, true }
        from version in new[] { "1.0.0", "1.1.0" }
        select new object[] { mode, typed, version };

    [Theory, MemberData(nameof(PublishedValueOutcomeCases))]
    public async Task An_activity_source_preserves_the_published_value_outcomes(string mode, bool typed, string installedVersion)
    {
        const string key = "Acme.Choose";
        const string input = "choices";
        const string consumer = Declared.ActivityRegistry.CatalogConsumer;
        string[] choices = mode == "empty" ? [] : ["Approve", "Reject"];
        string[] staticOutcomes = mode is "declared Done" or "unconditional" ? ["Done"] : [];
        var catchAll = mode switch { "explicit catch-all" => "Unmatched", "unconditional" => "Other", _ => null };
        var selected = mode switch { "explicit catch-all" => "Unmatched", "unconditional" => "Approve", _ => "Done" };
        string[] expected = mode switch
        {
            "empty" => ["Done"],
            "explicit catch-all" => ["Approve", "Done", "Reject", "Unmatched"],
            "unconditional" => ["Approve", "Other", "Reject"],
            _ => ["Approve", "Done", "Reject"]
        };
        var descriptor = new Declared.ActivityDescriptor(key, "1.0.0", Declared.ActivityKind.Leaf,
            [new(input, "String", false) { CollectionKind = "List", IsNullable = true }], [], staticOutcomes, [],
            null, false, Declared.SideEffectProfile.ReplaySafe, false, false, null, new("Choose"))
        {
            Result = typed ? new("Boolean") : null,
            ValueOutcomes = new(input, catchAll) { SelectsOnEveryCompletion = mode == "unconditional" }
        };
        var payload = JsonSerializer.SerializeToElement(descriptor, Elsa.Serialization.Core.JsonBaseline.Options);
        var contract = typed ? new ActivityContract(key, descriptor.Version, consumer, payload,
            [new(input, input, new("String", CollectionKind.List), false, true, false, null, ActivityValuePolicy.Default)],
            new(new("Boolean"), true, ActivityValuePolicy.Default, []), expected, new(consumer, key), SideEffectProfile.ReplaySafe) : null;
        var leaf = new ExecutableNode("choice", "choice", key, descriptor.Version, consumer, payload,
            new Dictionary<string, RuntimeInputBinding> { [input] = Literal(input, choices) },
            new Dictionary<string, string>(), activityContract: contract);
        var calls = 0;
        var registration = new Declared.ActivityRegistration(descriptor with { Version = installedVersion }, _ =>
        {
            calls++;
            return new PublishedChoice(typed, selected);
        });
        var registry = new KernelActivityRegistry([], [new ChoiceSource(registration)]);

        var workflow = NativeExecutableMapper.Map(Executable(leaf), KernelHostCapabilities.All, null, activityRegistry: registry);
        Assert.Equal(0, calls);
        using var services = new ServiceCollection().BuildServiceProvider();
        var invoker = new RegisteredLeafInvocation();
        var turn = await NativeTurn.StartAsync(workflow, new FixtureNativeOptions
        {
            RunRegisteredLeaf = (call, token) => invoker.RunAsync(services, call, token)
        });

        Assert.Equal(Contract.ActorStatus.Finished, turn.Status);
        Assert.Equal(1, calls);
        Assert.Equal("1.0.0", workflow.Root.Hosted!.PinnedVersion);
        Assert.Equal(expected, workflow.Root.Hosted.Outcomes.Order(StringComparer.Ordinal));
    }

    private sealed class ChoiceSource(Declared.ActivityRegistration registration) : Declared.IActivitySource
    {
        public IEnumerable<Declared.ActivityRegistration> Activities() => [registration];
    }

    private sealed class PublishedChoice(bool typed, string selected) : Declared.IActivity
    {
        [Declared.ActivityInput(Key = "choices")]
        public List<string>? Choices { get; set; }

        public ValueTask<Declared.ActivityTransition> ExecuteAsync(Declared.ActivityExecutionContext context) =>
            ValueTask.FromResult(new Declared.ActivityTransition(
                Declared.ActivityTransitionKind.Complete, typed ? JsonSerializer.SerializeToElement(true) : null, selected));
    }

    [Declared.Activity(RegisteredChoice), Declared.Version("1.0.0")]
    [Declared.ActivityOutcome("Done"), Declared.ActivityOutcome("Approved"), Declared.ActivityOutcome("Audit")]
    public class RegisteredChoiceActivity : Declared.Activity<bool>
    {
        [Declared.ActivityInput]
        public string Shape { get; set; } = "";

        protected override ValueTask<Declared.ActivityTransition> ExecuteAsync(Declared.ActivityExecutionContext context) => new(Shape switch
        {
            "default" => Complete(true) with { Outcome = null },
            "single" => Complete(true, "Approved"),
            "ordered" => Complete(true) with { Outcomes = ["Audit", "Approved"] },
            "none" => Complete(true) with { Outcomes = [] },
            _ => throw new InvalidOperationException("The choice test needs a known selection.")
        });
    }

    [Declared.Activity(RegisteredBackgroundChoice), Declared.Version("1.0.0"), Declared.Background]
    public sealed class RegisteredBackgroundChoiceActivity : RegisteredChoiceActivity;

    [Theory]
    [InlineData(false, new[] { "Done", "Failed", "ResponseTooLarge", "Timeout" })]
    [InlineData(true, new[] { "200", "404", "Failed", "ResponseTooLarge", "Timeout", "Unmatched status code" })]
    public void The_installed_http_descriptor_declares_exact_outcomes(bool configured, string[] expected)
    {
        const string input = nameof(Elsa.Activities.Http.Activities.SendHttpRequest.ExpectedStatusCodes);
        using var handler = new Answers(HttpStatusCode.OK);
        using var services = HttpServices(handler);
        var descriptor = Assert.Single(HttpSource(services).Activities()).Descriptor;
        var values = Assert.IsType<Declared.ActivityValueOutcomeDescriptor>(descriptor.ValueOutcomes);
        var bindings = new Dictionary<string, RuntimeInputBinding>();
        if (configured)
            bindings.Add(input, Literal(input, new[] { 200, 404 }, "Object"));

        var outcomes = descriptor.Outcomes.ToHashSet(StringComparer.Ordinal);
        ActivityOutcomeProjection.AddLiteralOutcomes(outcomes, bindings,
            values.InputKey, values.UnmatchedOutcome, values.SelectsOnEveryCompletion);

        Assert.Equal(expected, outcomes.Order(StringComparer.Ordinal));
    }

    // Spec 1208 FR-012a (the Done rule), from the removed HttpDrives: with expected codes every response selects its code
    // or the catch-all, never Done; without them a success selects Done.
    [Theory]
    [InlineData(new[] { 404 }, HttpStatusCode.NotFound, "404")]
    [InlineData(new[] { 404 }, HttpStatusCode.OK, "Unmatched status code")]
    [InlineData(new int[0], HttpStatusCode.OK, "Done")]
    public async Task With_expected_codes_a_response_selects_its_code_or_the_catch_all_never_Done(int[] expected, HttpStatusCode status, string selected)
    {
        string[] ports = ["Done", "404", "Unmatched status code", "Failed"];
        var targets = ports.Select((port, index) => SetOutput($"on-{index}", "selected", Literal("Value", port, "String"))).ToArray();
        RuntimeInputBinding[] inputs = expected.Length == 0
            ? [Literal("Url", "https://partner.example/items/7", "Uri")]
            : [Literal("Url", "https://partner.example/items/7", "Uri"), Literal("ExpectedStatusCodes", expected, "Object")];
        var root = Node("chart", Types.Flowchart,
            structure: Structure("elsa.flowchart.structure", new
            {
                startNodeId = "send",
                connections = ports.Select((port, index) => new { source = new { nodeId = "send", port }, target = new { nodeId = $"on-{index}" } }).ToArray()
            }),
            slots: [Slot("Flowchart.Activities", [SendHttp("send", inputs), .. targets])]);
        var workflow = MapRegisteredHttp(Executable(root));
        using var handler = new Answers(status);
        using var services = HttpServices(handler);
        var model = HttpModel(workflow, services);
        var started = await NativeTurn.StartAsync(model, workflow);
        var turn = await started.FinishJobsAsync(model);

        Assert.True(turn.Status == Contract.ActorStatus.Finished, turn.Output?.ToJsonString());
        Assert.Equal(selected, (string?)turn.Output!["selected"]);
    }

    // Spec 1208 FR-002b, from the removed IfRuntimeTests: If declares no Done, so every completion selects True or False
    // by name, and a connection from its Done port is never followed.
    [Theory]
    [InlineData(true, "True")]
    [InlineData(false, "False")]
    public async Task If_selects_True_or_False_by_name_and_never_Done(bool condition, string selected)
    {
        string[] ports = ["True", "False", "Done"];
        var root = Node("chart", Types.Flowchart,
            structure: Structure("elsa.flowchart.structure", new
            {
                startNodeId = "in-stock",
                connections = ports.Select(port => new { source = new { nodeId = "in-stock", port }, target = new { nodeId = $"on-{port}" } }).ToArray()
            }),
            slots: [Slot("Flowchart.Activities", [Node("in-stock", Types.If, [Literal("Condition", condition, "Boolean")], Structure("elsa.if.structure", new { then = (string?)null, @else = (string?)null })),
                .. ports.Select(port => SetOutput($"on-{port}", port, Literal("Value", port, "String")))])]);

        var turn = await NativeTurn.StartAsync(MapPrototype(Executable(root)));

        Assert.True(turn.Status == Contract.ActorStatus.Finished, turn.Output?.ToJsonString());
        var output = Assert.IsType<JsonObject>(turn.Output);
        Assert.Equal([selected], output.Select(member => member.Key));
    }

    // Spec 1208 FR-024, from the removed RootEmptySelectionCompletionTests and RuntimeDownstreamSchedulingTests: a root
    // that completes with an explicitly empty selection completes the workflow like any other success.
    [Fact]
    public async Task A_root_that_selects_no_outcome_completes_the_workflow()
    {
        var root = Node("decide", Types.RunJavaScript, [Literal("Script", "return complete(null, []);", "String")]);

        using var services = ScriptFixtureServices(new SelectsNothing());
        var turn = await NativeTurn.StartAsync(MapRegisteredScript(Executable(root), services),
            new FixtureNativeOptions { RunRegisteredLeaf = ScriptFixtureRunner(services) });

        Assert.Equal(Contract.ActorStatus.Finished, turn.Status);
    }

    // Spec 1208 FR-003, from the removed BackgroundActivityCompletionCodecSelectionTests: a background job's selection
    // crosses the job boundary unchanged, whether unspecified, empty or named.
    [Theory]
    [InlineData("unspecified")]
    [InlineData("empty")]
    [InlineData("named")]
    public void A_background_result_keeps_its_selection_across_the_job_boundary(string selection)
    {
        string[]? outcomes = selection switch { "empty" => [], "named" => ["Approved", "Audit"], _ => null };
        var result = new BackgroundResult(TransitionKind.Complete, JsonValue.Create(7), "Done", null, outcomes);

        var crossed = System.Text.Json.JsonSerializer.Deserialize<BackgroundResult>(System.Text.Json.JsonSerializer.Serialize<object>(result))!;

        Assert.Equal(outcomes, crossed.Outcomes);
        Assert.Equal("Done", crossed.Outcome);
    }

    private sealed class SelectsNothing : IJavaScriptScriptEvaluator
    {
        public ValueTask<JavaScriptScriptEvaluationResult> EvaluateAsync(JavaScriptScriptEvaluationRequest request) =>
            ValueTask.FromResult(new JavaScriptScriptEvaluationResult(null, JavaScriptOutcomeSelectionState.Empty));
    }

    private sealed class Answers(HttpStatusCode status) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent("{}") });
    }
}
