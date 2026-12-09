using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa.Expressions;
using Elsa.Expressions.Core.Contracts;
using Elsa.Expressions.Core.Models;
using Elsa.Expressions.JavaScript;
using Elsa.Expressions.JavaScript.Jint;
using Elsa.Serialization.Core;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.KernelHosting;
using Elsa.Workflows.Runtime.Services.Executables;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static Elsa.Workflows.Runtime.KernelHost.Tests.Compiled;
using Contract = Kernel.Foundation.Contracts;
using Native = Kernel.Native;

namespace Elsa.Workflows.Runtime.KernelHost.Tests;

/// <summary>Mapped workflows run on the Native model, and a Dispatch starts the artifact the host serves for its definition.</summary>
public sealed class MappedRunTests
{
    [Fact]
    public async Task A_mapped_workflow_runs_to_its_end_on_the_native_model()
    {
        var root = Sequence("root",
            Set("set", "v-x", RequestMember("value", "Order", "amount")),
            Intrinsic("correlate", WorkflowIntrinsicKind.SetCorrelationId, null, RequestMember(WorkflowIntrinsicInputKeys.Value, "Order", "id")),
            Node("check", Types.If, [Literal("Condition", true, "Boolean")], Structure("elsa.if.structure", new { then = "yes", @else = "no" }),
                [Slot("If.Then", SetOutput("yes", "total", VariableRead("value", "v-x"))), Slot("If.Else", SetOutput("no", "total", Literal("value", 0)))]),
            StructureTestsGraph(),
            SetOutput("approved", "approved", VariableRead("value", "v-out")),
            Intrinsic("finish", WorkflowIntrinsicKind.Finish, null, Literal(WorkflowIntrinsicInputKeys.Outcome, "Approved", "String")));
        var workflow = NativeExecutableMapper.Map(Executable(root, Variable("v-x", "x"), Variable("v-out", "out")));

        var turn = await NativeTurn.StartAsync(workflow, GraphOutputOptions(), input: new JsonObject { ["Order"] = new JsonObject { ["id"] = "order-42", ["amount"] = 12 } });

        Assert.Equal(Contract.ActorStatus.Finished, turn.Status);
        Assert.Equal(12, turn.Output!["total"]!.GetValue<int>());
        // The GraphActivity's body set its variable from its input and assigned its output, which the capture read.
        Assert.Equal(7, turn.Output["approved"]!.GetValue<int>());
        Assert.Equal("order-42", turn.Labels[Native.NativeLabels.CorrelationId]);
    }

    [Theory]
    [InlineData(false, 34)]
    [InlineData(true, 12)]
    public async Task Reusable_JavaScript_defaults_and_outputs_run_in_the_closed_boundary(bool supplyNull, int expected)
    {
        var executable = ReusableExpressions("JavaScript", "args.seed * 2",
            "(args['computed-key'] ?? 0) + variables.local + (variables.outside === undefined ? 1 : 100)", supplyNull);
        var services = ExpressionServices();
        new JavaScriptFeature().ConfigureServices(services);
        new JintFeature().ConfigureServices(services);
        await using var provider = services.BuildServiceProvider();

        var turn = await RunWithExpressions(executable, provider);

        Assert.Equal(Contract.ActorStatus.Finished, turn.Status);
        Assert.Equal(expected, turn.Output!["total"]!.GetValue<int>());
    }

    [Fact]
    public async Task A_registered_test_language_runs_both_boundary_members_without_JavaScript()
    {
        var services = ExpressionServices();
        services.AddScoped<IPortableExpressionHandler, BoundaryTestLanguage>();
        await using var provider = services.BuildServiceProvider();
        var executable = ReusableExpressions("boundary-test", "default", "output");

        var turn = await RunWithExpressions(executable, provider);

        Assert.Equal(Contract.ActorStatus.Finished, turn.Status);
        Assert.Equal(33, turn.Output!["total"]!.GetValue<int>());
    }

    [Fact]
    public async Task An_unused_default_does_not_require_its_language_to_be_installed()
    {
        var executable = ReusableExpressions("missing-default-language", "unused", "args['computed-key'] ?? 7",
            supplyNull: true, outputLanguage: "JavaScript");
        var services = ExpressionServices();
        new JavaScriptFeature().ConfigureServices(services);
        new JintFeature().ConfigureServices(services);
        await using var provider = services.BuildServiceProvider();

        var turn = await RunWithExpressions(executable, provider);

        Assert.Equal(Contract.ActorStatus.Finished, turn.Status);
        Assert.Equal(7, turn.Output!["total"]!.GetValue<int>());
    }

    [Fact]
    public async Task Duplicate_handler_registrations_fail_language_discovery()
    {
        var services = ExpressionServices();
        services.AddScoped<IPortableExpressionHandler, BoundaryTestLanguage>();
        services.AddScoped<IPortableExpressionHandler, BoundaryTestLanguage>();
        await using var provider = services.BuildServiceProvider();

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            RunWithExpressions(ReusableExpressions("boundary-test", "default", "output"), provider));

        Assert.Contains("More than one portable expression handler is registered", exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("boundary-test", "other", "sum")]
    [InlineData("other", "boundary-test", "computed-key")]
    public void A_missing_handler_refuses_publication_at_the_exact_boundary_member(string defaultLanguage, string outputLanguage, string member)
    {
        var executable = ReusableExpressions(defaultLanguage, "default", "output", outputLanguage: outputLanguage);
        var capabilities = KernelHostCapabilities.All with { SupportsExpressionLanguage = language => language == "boundary-test" };
        var refusal = Assert.Throws<NativeMappingRefusedException>(() => NativeExecutableMapper.Map(executable, capabilities));

        Assert.Equal("calculator", refusal.Node);
        Assert.Equal(member, refusal.Input);
        Assert.Contains("no portable expression handler", refusal.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("invalid", "output", "input default 'computed-key'")]
    [InlineData("default", "invalid", "output 'sum'")]
    public async Task An_incompatible_boundary_result_faults_the_named_member(string defaultSource, string outputSource, string member)
    {
        var services = ExpressionServices();
        services.AddScoped<IPortableExpressionHandler, BoundaryTestLanguage>();
        await using var provider = services.BuildServiceProvider();

        var turn = await RunWithExpressions(ReusableExpressions("boundary-test", defaultSource, outputSource), provider);

        Assert.Equal(Contract.ActorStatus.Faulted, turn.Status);
        Assert.Equal("expression.failed", turn.Output!["Code"]!.GetValue<string>());
        Assert.Contains(member, turn.Output["Message"]!.GetValue<string>(), StringComparison.Ordinal);
    }

    private static ServiceCollection ExpressionServices()
    {
        var services = new ServiceCollection();
        new ExpressionsFeature().ConfigureServices(services);
        services.AddSingleton<IWellKnownTypeRegistry>(new NumberTypes());
        return services;
    }

    private static async Task<NativeTurn> RunWithExpressions(WorkflowExecutable executable, IServiceProvider services)
    {
        var adapter = new PortableNativeExpressions(() =>
        {
            var scope = services.CreateAsyncScope();
            return (scope.ServiceProvider, scope);
        });
        await adapter.LoadLanguagesAsync();
        var capabilities = KernelHostCapabilities.All with { SupportsExpressionLanguage = adapter.SupportsLanguage };
        return await NativeTurn.StartAsync(NativeExecutableMapper.Map(executable, capabilities), new() { Expressions = adapter });
    }

    private static WorkflowExecutable ReusableExpressions(string language, string defaultSource, string outputSource, bool supplyNull = false,
        string? outputLanguage = null)
    {
        var type = new { alias = "Int32" };
        var descriptor = new
        {
            entryNodeId = "body",
            inputs = new object[]
            {
                new { referenceKey = "seed-key", name = "seed", type },
                new { referenceKey = "computed-key", name = "computed", type, @default = new { syntax = language, value = defaultSource } },
            },
            variables = new[]
            {
                new { referenceKey = "local-key", name = "local", type, initialValue = new { syntax = "Input", value = new { referenceKey = "seed-key" } } },
            },
            outputs = new[] { new { referenceKey = "sum", type } },
            outputMappings = new[]
            {
                new { outputReferenceKey = "sum", source = new { syntax = outputLanguage ?? language, value = new { inputBinding = "referenceKey", source = outputSource } } },
            },
        };
        var seed = Literal("seed-key", 11, "Int32");
        var graph = Node("calculator", "Acme.Calculator", supplyNull ? [seed, Literal("computed-key", null, "Int32")] : [seed],
            slots: [Slot("activity-graph", Sequence("body"))], captures: [Capture("sum", "result")],
            descriptorType: "elsa.graph-activity", descriptor: descriptor);
        return Executable(Sequence("root", graph, SetOutput("return", "total", VariableRead("value", "v-result"))),
            Variable("v-result", "result"), Variable("v-outside", "outside", 99, "Int32"));
    }

    private sealed class BoundaryTestLanguage : IPortableExpressionHandler, IAsyncDisposable
    {
        public string Language => "Boundary-Test";

        public async ValueTask DisposeAsync() => await Task.Yield();

        public ValueTask<JsonElement> EvaluateAsync(ExpressionEvaluationRequest request)
        {
            Assert.Equal("Int32", request.Definition.ResultType.Alias);
            Assert.True(request.Capabilities.IsBindingReadonly);
            var args = request.ArgumentValues();
            if (request.Definition.Source == "default")
            {
                Assert.Equal(["seed"], args.Keys);
                Assert.Null(request.VariableReader);
                return ValueTask.FromResult(JsonSerializer.SerializeToElement(args["seed"].GetInt32() * 2));
            }
            if (request.Definition.Source == "invalid")
                return ValueTask.FromResult(JsonSerializer.SerializeToElement("not an integer"));

            Assert.Equal(["local"], request.VariableReader!.CandidateNames);
            Assert.Equal(ExpressionVariableReadOutcome.Missing, request.VariableReader.Read("outside").Outcome);
            return ValueTask.FromResult(JsonSerializer.SerializeToElement(args["computed-key"].GetInt32() +
                request.VariableReader.Read("local").Value.GetInt32()));
        }
    }

    [Fact]
    public async Task A_script_in_a_reusable_activitys_body_reads_the_variables_the_body_sees()
    {
        // Spec 1222 FR-008: placement marks a body's script without candidates, and every read it makes, named or
        // computed, is served from the body's variables. The body sets total from its input (7). The workflow's own
        // variable is not visible in the body, so it reads undefined, with a VF-READ-001 warning (FR-011).
        var script = Expression("value", "JavaScript", "variables.total + variables['to' + 'tal'] + (variables.out === undefined ? 1 : 100)", "Int32",
            fallback: new VariableReadFallback([]));
        var root = Sequence("root", Set("seed", "v-out", Literal("value", 50, "Int32")),
            MappingStructureTests.Graph("approve", out _, assigned: script), SetOutput("approved", "approved", VariableRead("value", "v-out")));
        var workflow = NativeExecutableMapper.Map(Executable(root, Variable("v-out", "out")));
        var services = new ServiceCollection();
        new ExpressionsFeature().ConfigureServices(services);
        new JavaScriptFeature().ConfigureServices(services);
        new JintFeature().ConfigureServices(services);
        await using var provider = services.BuildServiceProvider();
        var warnings = new Warnings();
        var validator = new WorkflowExecutableInputValidator(new NumberTypes());

        var turn = await NativeTurn.StartAsync(workflow, new()
        {
            ValidateGraphOutput = (output, value) => KernelShellRuntime.IsValidGraphOutput(validator, output, value),
            Expressions = new PortableNativeExpressions(() => (provider, new NoLifetime()), warnings),
        });

        Assert.Equal(Contract.ActorStatus.Finished, turn.Status);
        Assert.Equal(15, turn.Output!["approved"]!.GetValue<int>());
        Assert.Equal(["VF-READ-001:out"], warnings.Reported.Select(warning => $"{warning.Code}:{warning.Details!["variable"]}"));
    }

    [Fact]
    public async Task A_placed_body_sets_its_own_variable_and_labels_the_calling_instance()
    {
        // Spec 1244 FR-005 and FR-008 (#6737): a body as placement leaves it. The Set's target, the pinned read
        // and the plain read carry the placed boundary's id as the scope of the body's own variable. The body sets total
        // from its input (7), doubles it, and correlates and names the instance that called it.
        var pinned = new Dictionary<string, ExpressionParameterBinding> { ["variables.total"] = new VariableExpressionParameterBinding("approve", "v-total", ExpressionParameterSurfaces.Variables) };
        var steps = Sequence("steps",
            Intrinsic("double", WorkflowIntrinsicKind.Set, new RuntimeVariableReference("v-total", "approve"),
                Expression(WorkflowIntrinsicInputKeys.Value, "JavaScript", "variables.total * 2", "Int32", parameters: pinned)),
            Intrinsic("correlate", WorkflowIntrinsicKind.SetCorrelationId, null, Literal(WorkflowIntrinsicInputKeys.Value, "order-7", "String")),
            Intrinsic("name", WorkflowIntrinsicKind.SetInstanceName, null, Literal(WorkflowIntrinsicInputKeys.Value, "Order 7", "String")));
        var root = Sequence("root",
            MappingStructureTests.Graph("approve", out _, assigned: VariableRead("value", "v-total", scope: "approve"), inner: steps),
            SetOutput("approved", "approved", VariableRead("value", "v-out")));
        var workflow = NativeExecutableMapper.Map(Executable(root, Variable("v-out", "out")));
        var services = new ServiceCollection();
        new ExpressionsFeature().ConfigureServices(services);
        new JavaScriptFeature().ConfigureServices(services);
        new JintFeature().ConfigureServices(services);
        await using var provider = services.BuildServiceProvider();
        var validator = new WorkflowExecutableInputValidator(new NumberTypes());

        var turn = await NativeTurn.StartAsync(workflow, new()
        {
            ValidateGraphOutput = (output, value) => KernelShellRuntime.IsValidGraphOutput(validator, output, value),
            Expressions = new PortableNativeExpressions(() => (provider, new NoLifetime()), new Warnings()),
        });

        Assert.True(turn.Status == Contract.ActorStatus.Finished, turn.Output?.ToJsonString());
        Assert.Equal(14, turn.Output!["approved"]!.GetValue<int>());
        Assert.Equal("order-7", turn.Labels[Native.NativeLabels.CorrelationId]);
        Assert.Equal("Order 7", turn.Labels[Native.NativeLabels.InstanceName]);
    }

    private sealed class Warnings : IExecutionWarningSink
    {
        public List<ExecutionWarning> Reported { get; } = [];
        public void Report(ExecutionWarning warning) => Reported.Add(warning);
    }

    private sealed class NoLifetime : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    [Theory]
    [InlineData(false, "null", "activity.graph.output-null")]
    [InlineData(false, "42.5", null)]
    [InlineData(true, "null", null)]
    [InlineData(false, "\"not a number\"", "activity.graph.output-invalid")]
    public async Task A_scoped_set_output_checks_the_evaluated_value(bool isNullable, string amountJson, string? faultCode)
    {
        var graph = MappingStructureTests.Graph("approve", out _, isNullable: isNullable, amount: Request("amount", "amount"), outputType: "Double");
        var root = Sequence("root", graph, SetOutput("approved", "approved", VariableRead("value", "v-out")),
            SetOutput("legacy", "legacy", Literal("value", null)));
        var workflow = NativeExecutableMapper.Map(Executable(root, Variable("v-out", "out")));

        var turn = await NativeTurn.StartAsync(workflow, GraphOutputOptions(), input: new JsonObject { ["amount"] = JsonNode.Parse(amountJson) });

        if (faultCode is not null)
        {
            Assert.Equal(Contract.ActorStatus.Faulted, turn.Status);
            Assert.Equal(faultCode, turn.Output?["Code"]?.GetValue<string>());
            return;
        }

        Assert.Equal(Contract.ActorStatus.Finished, turn.Status);
        var output = Assert.IsType<JsonObject>(turn.Output);
        Assert.True(output.TryGetPropertyValue("approved", out var assigned));
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(amountJson), assigned));
        Assert.True(output.TryGetPropertyValue("legacy", out var legacy));
        Assert.Null(legacy);
    }

    [Fact]
    public async Task Console_activities_write_to_their_own_model_output()
    {
        var workflow = Native.Wf.Workflow("console", Native.Wf.Sequence("root",
            Native.Wf.WriteLine("line", "first"), Native.Wf.WriteLines("lines", Native.Binding.Literal(new[] { "second", "third" }))));
        using var first = new StringWriter();
        using var second = new StringWriter();

        await Task.WhenAll(NativeTurn.StartAsync(workflow, new Native.NativeExecutionOptions { ConsoleOutput = first }),
            NativeTurn.StartAsync(workflow, new Native.NativeExecutionOptions { ConsoleOutput = second }));

        var expected = string.Join(Environment.NewLine, ["first", "second", "third", ""]);
        Assert.Equal(expected, first.ToString());
        Assert.Equal(expected, second.ToString());
    }

    [Fact]
    public async Task A_loop_body_reads_its_item_and_index_on_the_native_model()
    {
        var root = Sequence("root",
            Node("each", Types.ForEach, [Literal("Collection", new[] { "a", "b", "c" })], Structure("elsa.foreach.structure", new { body = "item-body" }),
                [Slot("ForEach.Body", Sequence("item-body",
                    Set("item", "v-item", VariableRead("value", "currentItem", scope: "each")),
                    Set("position", "v-position", VariableRead("value", "currentIndex", scope: "each"))))]),
            Node("count", Types.For, [Literal("Start", 0, "Int32"), Literal("End", 4, "Int32")], Structure("elsa.for.structure", new { body = "pass" }),
                [Slot("For.Body", Set("pass", "v-index", VariableRead("value", "index", scope: "count")))]),
            SetOutput("item-out", "item", VariableRead("value", "v-item")),
            SetOutput("position-out", "position", VariableRead("value", "v-position")),
            SetOutput("index-out", "index", VariableRead("value", "v-index")));
        var workflow = NativeExecutableMapper.Map(Executable(root, Variable("v-item", "item"), Variable("v-position", "position"), Variable("v-index", "lastIndex")));

        var turn = await NativeTurn.StartAsync(workflow);

        Assert.Equal(Contract.ActorStatus.Finished, turn.Status);
        Assert.Equal("c", turn.Output!["item"]!.GetValue<string>());
        Assert.Equal(2, turn.Output["position"]!.GetValue<int>());
        Assert.Equal(3, turn.Output["index"]!.GetValue<int>());
    }

    private static ExecutableNode StructureTestsGraph() => MappingStructureTests.Graph("approve", out _);

    private static Native.NativeExecutionOptions GraphOutputOptions()
    {
        var validator = new WorkflowExecutableInputValidator(new NumberTypes());
        return new() { ValidateGraphOutput = (output, value) => KernelShellRuntime.IsValidGraphOutput(validator, output, value) };
    }

    private sealed class NumberTypes : IWellKnownTypeRegistry
    {
        private static readonly IReadOnlyDictionary<string, Type> Types = new Dictionary<string, Type>(StringComparer.Ordinal)
        {
            ["Int32"] = typeof(int),
            ["Double"] = typeof(double)
        };

        public void RegisterType(Type type, string alias) => throw new NotSupportedException();
        public bool TryGetAlias(Type type, out string alias) => throw new NotSupportedException();
        public bool TryGetType(string alias, out Type type) => Types.TryGetValue(alias, out type!);
        public IEnumerable<Type> ListTypes() => Types.Values;
        public string GetAliasOrDefault(Type type) => throw new NotSupportedException();
        public Type GetTypeOrDefault(string alias) => Types.GetValueOrDefault(alias, typeof(object));
        public bool TryGetTypeOrDefault(string alias, out Type type) => TryGetType(alias, out type);
    }

    [Fact]
    public async Task A_selected_turn_reloads_its_exact_plan_and_keeps_it_when_the_registry_changes_again()
    {
        var selected = ExactPlan("selected", "expected");
        var replacement = ExactPlan("replacement", "wrong");
        var child = Native.Wf.Workflow("child", Native.Wf.Sequence("empty"));
        var registry = new Native.WorkflowRegistry().Add(replacement);
        var loads = new List<string>();
        var model = new Native.NativeExecutionModel(registry, new Native.NativeExecutionOptions
        {
            ResolveWorkflow = (id, _) =>
            {
                loads.Add(id);
                return ValueTask.FromResult<Native.Workflow?>(selected);
            },
            ServedWorkflow = _ =>
            {
                registry.Add(replacement);
                return Native.ServedDefinition.FromWorkflow(child);
            }
        });

        var finished = await NativeTurn.StartAsync(model, selected);

        Assert.Equal([selected.Id], loads);
        Assert.Single(finished.Children);
        Assert.Same(replacement, registry.Get(selected.Id));
        Assert.Equal("expected", finished.Output?["value"]?.GetValue<string>());

        static Native.Workflow ExactPlan(string selection, string output) => new("same-id", Native.Wf.Sequence("root",
            Native.Wf.Dispatch("dispatch", "child", wait: false), Native.Wf.SetOutput("output", "value", output)))
            { ExecutableSelection = selection };
    }

    [Fact]
    public async Task A_same_id_resolver_result_cannot_run_a_different_selected_executable()
    {
        var selected = new Native.Workflow("artifact", Native.Wf.WriteLine("out", "selected")) { ExecutableSelection = "selected" };
        var replacement = new Native.Workflow(selected.Id, Native.Wf.WriteLine("out", "different")) { ExecutableSelection = "different" };
        var registry = new Native.WorkflowRegistry();
        var model = new Native.NativeExecutionModel(registry, new Native.NativeExecutionOptions
        {
            ResolveWorkflow = (_, _) => ValueTask.FromResult<Native.Workflow?>(replacement)
        });

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => NativeTurn.StartAsync(model, selected));

        Assert.Equal("The exact executable selected for this workflow is unavailable.", error.Message);
        Assert.False(registry.Contains(selected.Id));
    }

    [Fact]
    public async Task A_background_job_reloads_the_identity_in_its_retained_recipe()
    {
        var selected = new Native.Workflow("artifact", Native.Wf.Call("call", "expected")) { ExecutableSelection = "selected" };
        var replacement = new Native.Workflow(selected.Id, Native.Wf.Call("wrong-node", "wrong")) { ExecutableSelection = "different" };
        var first = await NativeTurn.StartAsync(selected);
        var recipe = Assert.Single(first.Native.Waits).Value.Job!;
        var args = JsonSerializer.Deserialize<Native.BackgroundArgs>(recipe.Arguments!)!;
        Assert.Equal(selected.ExecutableSelection, args.ExecutableSelection);
        var job = new BackgroundJob(first.Instance.Ref, recipe.Key, recipe.Arguments);
        var registry = new Native.WorkflowRegistry().Add(replacement);
        var model = new Native.NativeExecutionModel(registry, new Native.NativeExecutionOptions
        {
            ResolveWorkflow = (_, _) => ValueTask.FromResult<Native.Workflow?>(selected)
        });

        var result = Assert.IsType<Native.BackgroundResult>(await model.ExecuteJobAsync(job, CancellationToken.None));

        Assert.Equal("answer of expected", result.Result?.GetValue<string>());
        Assert.Same(selected, registry.Get(selected.Id));
    }

    private sealed record BackgroundJob(Contract.ActorRef Actor, string Key, string? Arguments) : Contract.IJob
    {
        public string AttemptId => "attempt";
        public int AttemptNumber => 1;
        public long? Deadline => null;
    }

    [Fact]
    public async Task A_migration_uses_the_selected_runs_logical_definition_after_cold_material_resolution()
    {
        var source = new Native.Workflow("before", Native.Wf.Event("wait", "ready"), definition: "logical")
            { ExecutableSelection = "first-material" };
        var canonical = new Native.Workflow(source.Id, source.Root, definition: "original-source")
            { ExecutableSelection = source.ExecutableSelection };
        var target = new Native.Workflow("after", Native.Wf.Event("wait", "ready"), definition: source.Definition)
            { ExecutableSelection = "second-material" };
        var turn = await NativeTurn.StartAsync(source);
        var model = new Native.NativeExecutionModel(new Native.WorkflowRegistry().Add(canonical).Add(target));

        var refusal = model.ValidateMigration(turn.Instance with { Definition = source.Definition }, turn.State, target.Id, out var selection);

        Assert.Null(refusal);
        Assert.Equal(target.ExecutableSelection, selection);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_dispatch_starts_the_artifact_the_host_serves_for_its_definition(bool wait)
    {
        var workflow = NativeExecutableMapper.Map(Executable(Node("dispatch", Types.Dispatch,
            [Literal("WorkflowDefinitionId", "invoicing", "String"), Literal("WaitForCompletion", wait, "Boolean")])));
        // A publish lands between any two reads: a second read would see version 5.
        var reads = 0;
        var served = new Native.NativeExecutionOptions
        {
            ServedWorkflow = id => id == "invoicing" ? Native.ServedDefinition.By(++reads == 1 ? "invoicing-artifact-4" : "invoicing-artifact-5") : Native.ServedDefinition.None,
        };

        var resolved = await NativeTurn.StartAsync(workflow, served);
        var unresolved = await NativeTurn.StartAsync(workflow);

        // Read once, and that answer checked and started the child.
        Assert.Equal(1, reads);
        var (start, detached) = Assert.Single(resolved.Children);
        Assert.Equal(("invoicing-artifact-4", !wait), (start.Workflow, detached));
        // A host that serves no publications starts the id itself.
        Assert.Equal("invoicing", Assert.Single(unresolved.Children).Start.Workflow);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_dispatch_keeps_the_identity_from_its_exact_served_selection(bool wait)
    {
        var parent = NativeExecutableMapper.Map(Executable(Node("dispatch", Types.Dispatch,
            [Literal("WorkflowDefinitionId", "invoice", "String"), Literal("WaitForCompletion", wait, "Boolean")])));
        var selected = NativeExecutableMapper.Map(ExecutableOf("invoice-id", "invoice", WriteLine("old", Literal("text", "old"))));
        var replacement = new Native.Workflow(selected.Id, new Native.Node("replacement", typeof(Native.WriteLine)), definition: selected.Definition)
            { ExecutableSelection = "different material" };
        var registry = new Native.WorkflowRegistry().Add(parent).Add(selected);
        var model = new Native.NativeExecutionModel(registry, new Native.NativeExecutionOptions
        {
            ServedWorkflow = _ =>
            {
                registry.Add(replacement);
                return Native.ServedDefinition.FromWorkflow(selected);
            }
        });

        var (start, detached) = Assert.Single((await NativeTurn.StartAsync(model, parent)).Children);
        Assert.Equal((selected.Id, selected.Definition, selected.ExecutableSelection, !wait),
            (start.Workflow, start.Definition, start.ExecutableSelection, detached));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_dispatch_of_a_definition_the_host_does_not_publish_faults_before_a_child_starts(bool wait)
    {
        var workflow = NativeExecutableMapper.Map(Executable(Node("dispatch", Types.Dispatch,
            [Literal("WorkflowDefinitionId", "invoicing", "String"), Literal("WaitForCompletion", wait, "Boolean")])));
        var resolves = new List<string>();
        var publishing = new Native.NativeExecutionOptions
        {
            ServedWorkflow = _ => Native.ServedDefinition.None,
            // A stored artifact of that id exists: the Dispatch still does not reach it.
            ResolveWorkflow = (id, _) =>
            {
                resolves.Add(id);
                return ValueTask.FromResult<Native.Workflow?>(NativeExecutableMapper.Map(ExecutableOf(id, id, WriteLine("w", Literal("text", "stored")))));
            },
        };

        var unknown = await NativeTurn.StartAsync(workflow, publishing);

        Assert.Empty(unknown.Children);
        Assert.Empty(resolves);
        Assert.Equal(Contract.ActorStatus.Faulted, unknown.Status);
        Assert.Equal(("dispatch.unpublished", "Dispatch Workflow names definition 'invoicing', which is not published on this host. Publish it, then run the workflow again."),
            (unknown.Output?["Code"]?.GetValue<string>(), unknown.Output?["Message"]?.GetValue<string>()));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_dispatch_of_a_definition_several_channels_serve_without_a_default_faults(bool wait)
    {
        var workflow = NativeExecutableMapper.Map(Executable(Node("dispatch", Types.Dispatch,
            [Literal("WorkflowDefinitionId", "invoicing", "String"), Literal("WaitForCompletion", wait, "Boolean")])));

        var turn = await NativeTurn.StartAsync(workflow, new Native.NativeExecutionOptions { ServedWorkflow = _ => Native.ServedDefinition.SeveralServe });

        Assert.Empty(turn.Children);
        Assert.Equal(Contract.ActorStatus.Faulted, turn.Status);
        Assert.Equal(("dispatch.ambiguous", "Definition 'invoicing' is published in several channels and none is 'default'. Publish it to the default channel."),
            (turn.Output?["Code"]?.GetValue<string>(), turn.Output?["Message"]?.GetValue<string>()));
    }

    [Fact]
    public async Task A_dispatch_of_a_workflow_the_registry_holds_starts_it_on_a_publishing_host()
    {
        var workflow = NativeExecutableMapper.Map(Executable(Node("dispatch", Types.Dispatch,
            [Literal("WorkflowDefinitionId", "helper", "String"), Literal("WaitForCompletion", true, "Boolean")])));
        var helper = NativeExecutableMapper.Map(ExecutableOf("helper", "helper", WriteLine("w", Literal("text", "help"))));
        var model = new Native.NativeExecutionModel(new Native.WorkflowRegistry().Add(workflow).Add(helper),
            new Native.NativeExecutionOptions { ServedWorkflow = _ => Native.ServedDefinition.None });

        var turn = await NativeTurn.StartAsync(model, workflow);

        Assert.Equal("helper", Assert.Single(turn.Children).Start.Workflow);
    }
}
