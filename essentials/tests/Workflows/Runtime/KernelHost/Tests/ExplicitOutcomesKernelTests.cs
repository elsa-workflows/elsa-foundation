using Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore;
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
        var invoker = new RegisteredLeafInvocation(null);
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
        var invoker = new RegisteredLeafInvocation(null);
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
            Assert.True(assignments.SupportsAssignmentCapture);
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
        new("choice", "choice", RegisteredChoice, "1.0.0",
            new RuntimeActivityDescriptor(Declared.ActivityRegistry.CatalogConsumer, RuntimeActivityDescriptor.InitialSchemaVersion,
                JsonSerializer.SerializeToElement(new { })),
            new Dictionary<string, RuntimeInputBinding> { ["Shape"] = Literal("Shape", shape, "String") }, new Dictionary<string, string>(),
            background ? ActivityExecutionPlacement.Background : ActivityExecutionPlacement.Inline);

    [Declared.Activity(RegisteredChoice), Declared.Version("1.0.0")]
    [Declared.ActivityOutcome("Done"), Declared.ActivityOutcome("Approved"), Declared.ActivityOutcome("Audit")]
    public sealed class RegisteredChoiceActivity : Declared.Activity<bool>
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

        using var services = ScriptFixtureServices();
        var turn = await NativeTurn.StartAsync(MapRegisteredScript(Executable(root), services),
            new FixtureNativeOptions { Scripts = new SelectsNothing(), RunRegisteredLeaf = ScriptFixtureRunner(services) });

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

    private sealed class SelectsNothing : INativeScripts
    {
        public ValueTask<NativeScriptResult> EvaluateAsync(string script, JsonObject arguments, bool undefinedAsNull, CancellationToken cancellationToken) =>
            ValueTask.FromResult(new NativeScriptResult(null, NativeScriptSelection.Empty));
    }

    private sealed class Answers(HttpStatusCode status) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent("{}") });
    }
}
