using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa.Activities.Runtime.Core.Models;
using Elsa.Activities.Scripting;
using Elsa.Expressions;
using Elsa.Expressions.Core.Contracts;
using Elsa.Expressions.Core.Models;
using Elsa.Expressions.JavaScript;
using Elsa.Expressions.JavaScript.Core.Contracts;
using Elsa.Expressions.JavaScript.Jint;
using Elsa.Workflows.Runtime.Core.Constants;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.KernelHosting;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static Elsa.Workflows.Runtime.KernelHost.Tests.Compiled;
using Contract = Kernel.Foundation.Contracts;
using Native = Kernel.Native;

namespace Elsa.Workflows.Runtime.KernelHost.Tests;

/// <summary>
/// Spec 1264 (#6792): a Run JavaScript body on the kernel host reads and writes workflow variables, outputs, the
/// correlation id and the instance name, and its writes commit with the step (ADR 0090, kept by ADR 0099).
/// <para>
/// These are the acceptance tests of an interim piece of ADR 0101 slice 3 (#6779). When slice 3 moves Run JavaScript into
/// its module class, they stay as its acceptance criteria: workflow variables are usable in JavaScript. The wiring they
/// run through is not meant as the settled contract.
/// </para>
/// </summary>
public sealed class ScriptWorkflowStateKernelTests : IAsyncLifetime
{
    private ServiceProvider _provider = null!;

    public Task InitializeAsync()
    {
        var services = new ServiceCollection();
        new ExpressionsFeature().ConfigureServices(services);
        new JavaScriptFeature().ConfigureServices(services);
        new JintFeature().ConfigureServices(services);
        new ActivitiesScriptingFeature().ConfigureServices(services);
        _provider = services.BuildServiceProvider();
        return Task.CompletedTask;
    }

    public async Task DisposeAsync() => await _provider.DisposeAsync();

    [Theory]
    [InlineData("return 42;", null)]
    [InlineData("return complete(42, 'Audit');", new[] { "Audit" })]
    [InlineData("return complete(42, ['Approved', 'Audit']);", new[] { "Approved", "Audit" })]
    [InlineData("return complete(42, []);", new string[0])]
    public async Task The_registered_module_returns_the_exact_ordered_selection(string source, string[]? selected)
    {
        var completed = await RunRegisteredScriptAsync(new JsonObject
        {
            ["script"] = source, ["possibleOutcomes"] = new JsonArray("Approved", "Audit")
        });

        Assert.Equal(Native.TransitionKind.Complete, completed.Kind);
        Assert.Equal(selected is { Length: not 1 } ? selected : null, completed.Outcomes);
        Assert.Equal(selected ?? ["Done"], completed.Selection);
        Assert.Equal(42, (int?)completed.Result?["value"]);
    }

    [Theory]
    [InlineData("null", "5", "null", null, false)]
    [InlineData("\"return null;\"", "null", "null", null, true)]
    [InlineData("\"return undefined;\"", "null", "null", null, false)]
    [InlineData("5", "null", "null", "javascript.script.invalid", false)]
    [InlineData("\"return 1;\"", "5", "null", "javascript.arguments.invalid", false)]
    [InlineData("null", "5", "[true]", "javascript.outcomes.invalid", false)]
    public async Task The_registered_module_preserves_typed_input_refusals_and_null_result_presence(
        string script, string args, string outcomes, string? fault, bool returned)
    {
        var result = await RunRegisteredScriptAsync(new JsonObject
        {
            ["script"] = JsonNode.Parse(script), ["arguments"] = JsonNode.Parse(args), ["possibleOutcomes"] = JsonNode.Parse(outcomes)
        });

        Assert.Equal(fault, result.Fault?.Code);
        if (fault is null)
        {
            Assert.Equal(Native.TransitionKind.Complete, result.Kind);
            Assert.Equal(returned, result.Result!.AsObject().ContainsKey("value"));
            Assert.Null(result.Result["value"]);
        }
    }

    [Fact]
    public async Task The_registered_module_preserves_a_numeric_outcome_as_its_authored_name()
    {
        var result = await RunRegisteredScriptAsync(new JsonObject
        {
            ["script"] = "return complete(42, '7');", ["possibleOutcomes"] = new JsonArray(7)
        });
        Assert.True(result.Kind == Native.TransitionKind.Complete, result.Fault?.Message);
        Assert.Equal(["7"], result.Selection);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("null")]
    [InlineData("{}")]
    public async Task Omitted_and_null_script_arguments_both_supply_an_empty_argument_object(string? arguments)
    {
        var inputs = new JsonObject { ["script"] = "return Object.keys(args).length;" };
        if (arguments is not null) inputs["arguments"] = JsonNode.Parse(arguments);
        var result = await RunRegisteredScriptAsync(inputs);

        Assert.True(result.Kind == Native.TransitionKind.Complete, result.Fault?.Message);
        Assert.Equal(0, (int?)result.Result?["value"]);
    }

    [Fact]
    public void The_installed_script_has_a_single_direct_registration_with_the_exact_adapter()
    {
        using var scope = _provider.CreateScope();
        var services = scope.ServiceProvider;
        var registration = Assert.Single(services.GetRequiredService<Elsa.Activities.IActivityRegistry>().All);
        var type = typeof(Elsa.Activities.Scripting.Activities.RunJavaScript);
        var legacy = Assert.Single(new LegacyActivitySource([new RuntimeActivityRegistration(type)], services).Activities());
        Assert.Same(type, registration.ImplementationType);
        Assert.True(registration.FactoryBindsDeclaredImplementation);
        Assert.True(registration.UsesInvocationVariables);
        Assert.Null(registration.Unavailable);
        Assert.Null(LegacyActivitySource.BridgeFor(registration));
        Assert.Null(RegisteredLeafInvocation.AdapterBindingRefusal(type, registration.BindingImplementationType!));
        Assert.Equal(JsonSerializer.Serialize(legacy.Descriptor), JsonSerializer.Serialize(registration.Descriptor));
        Assert.Contains("registered more than once", Assert.Throws<ArgumentException>(() =>
            new Elsa.Activities.ActivityRegistry([legacy, registration])).Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_scripts_value_warnings_are_recorded_on_its_step(bool protectedArguments)
    {
        // Spec 1232: a dropped property, an array hole and a computed NaN are each reported, never silently changed.
        var warnings = new List<Native.NativeWarning>();
        var completed = await RunRegisteredScriptAsync(new JsonObject
        {
            ["script"] = "return { customer: { privateKey: undefined }, n: NaN, items: [undefined] };"
        }, warnings.Add, protectedArguments ? ["arguments"] : []);

        Assert.Equal(Native.TransitionKind.Complete, completed.Kind);
        Assert.Equal(["VF-NUM-001", "VF-UNDEF-002", "VF-UNDEF-003"], warnings.Select(warning => warning.Code).Order());
        Assert.Equal(!protectedArguments, JsonSerializer.Serialize(warnings).Contains("privateKey", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_step_with_a_secret_input_records_a_warning_in_its_protected_form(bool hasSecret)
    {
        var warnings = new List<Native.NativeWarning>();
        var secrets = new Dictionary<string, Native.NativeSecretReference>(StringComparer.Ordinal);
        if (hasSecret) secrets.Add("apiKey", new("partner-key"));
        using var services = new RegisteredActivationServices(_provider, null, null,
            new Native.NativeHostedCall("Tests.Warns", [], "run", "frame", "step", 0, "effect") { Secrets = secrets, Warn = warnings.Add });
        var warning = ExecutionWarning.FromJsonConversion("VF-UNDEF-002", "$.customer.privateKey", typeof(object), null, "result");
        Assert.NotNull(warning.ProtectedForm);

        ((IExecutionWarningSink)services).Report(warning);

        Assert.Equal(!hasSecret, JsonSerializer.Serialize(Assert.Single(warnings)).Contains("privateKey", StringComparison.Ordinal));
    }

    private async Task<Native.Transition> RunRegisteredScriptAsync(JsonObject inputs, Action<Native.NativeWarning>? onWarning = null,
        IReadOnlyList<string>? protectedInputs = null)
    {
        using var scope = _provider.CreateScope();
        var registration = ScriptRegistration(scope.ServiceProvider);
        Assert.Null(NativeExecutableMapper.FindPrototype(registration));
        var leaf = new Native.HostedActivityRef(registration.Descriptor.Type)
        {
            ActivationRegistration = registration,
            UsesScripts = true,
            PinnedVersion = registration.Descriptor.Version,
            ProtectedInputs = protectedInputs,
            Outcomes = ["Done", "Audit", "Approved", "7"]
        };
        var invocation = new RegisteredLeafInvocation();
        var context = new Native.ActivityContext(new Contract.ActorRef("inline-script"), "frame", "run", 0,
            CancellationToken.None, "", "effect")
        {
            OnWarning = onWarning,
            RunRegisteredLeaf = (call, token) => invocation.RunInScopeAsync(_provider.CreateAsyncScope(), call, token, appliesConnections: false)
        };

        return await Native.RegisteredLeaf.ExecuteAsync(leaf, inputs, context);
    }

    [Fact]
    public async Task A_script_that_updates_a_variable_is_read_by_a_later_step()
    {
        // SC-001: the converted form of Elsa 3's setTotal(getTotal() * 0.9).
        var root = Sequence("root",
            Script("discount", "variables.Total = variables.Total * 0.9;"),
            SetOutput("after", "total", VariableRead("value", "v-total")));

        var turn = await RunAsync(root, Variable("v-total", "Total", 100, "Double"));

        Assert.Equal(Contract.ActorStatus.Finished, turn.Status);
        Assert.Equal(90, turn.Output!["total"]!.GetValue<double>());
    }

    [Fact]
    public async Task A_script_reads_a_variable_by_a_literal_and_by_a_computed_name()
    {
        var root = Sequence("root",
            Script("read", "const name = 'To' + 'tal'; return getVariable('Total') + variables[name] + (variables.Unknown === undefined ? 1 : 1000);",
                captures: [Capture("result", "Sum")]),
            SetOutput("after", "sum", VariableRead("value", "v-sum")));

        var turn = await RunAsync(root, Variable("v-total", "Total", 20, "Int32"), Variable("v-sum", "Sum"));

        Assert.Equal(Contract.ActorStatus.Finished, turn.Status);
        Assert.Equal(41, turn.Output!["sum"]!.GetValue<int>());
    }

    [Fact]
    public async Task SetVariable_writes_the_variable_whole()
    {
        var turn = await RunAsync(Sequence("root", Script("set", "setVariable('Status', 'done');")), Variable("v-status", "Status", "open", "String"));

        Assert.Equal(Contract.ActorStatus.Finished, turn.Status);
        Assert.Equal("done", turn.Native.Variables["Status"]!.GetValue<string>());
    }

    [Fact]
    public async Task A_script_that_writes_and_then_throws_writes_nothing()
    {
        var turn = await RunAsync(Sequence("root", Script("fail", "variables.Status = 'done'; throw new Error('boom');")),
            Variable("v-status", "Status", "open", "String"));

        Assert.Equal(Contract.ActorStatus.Faulted, turn.Status);
        Assert.Equal("javascript.failed", (string?)turn.Output!["Code"]);
        Assert.Equal("open", turn.Native.Variables["Status"]!.GetValue<string>());
    }

    [Fact]
    public async Task A_loop_item_is_read_only_to_a_script()
    {
        var root = Node("loop", Types.ForEach, [Literal("Collection", new[] { 1, 2 })], Structure("elsa.foreach.structure", new { body = "change" }),
            [Slot("ForEach.Body", Script("change", "variables.Seen = variables.currentItem; variables.currentItem = 5;"))]);

        var turn = await RunAsync(root, Variable("v-seen", "Seen", 0, "Int32"));

        Assert.Equal(Contract.ActorStatus.Faulted, turn.Status);
        Assert.Contains("read-only", (string?)turn.Output!["Message"], StringComparison.Ordinal);
        Assert.Equal(0, turn.Native.Variables["Seen"]!.GetValue<int>());
    }

    [Fact]
    public async Task A_write_to_an_undeclared_variable_faults_the_step()
    {
        var turn = await RunAsync(Sequence("root", Script("write", "variables.Total = 2; variables.Nowhere = 1;")), Variable("v-total", "Total", 1, "Int32"));

        Assert.Equal(Contract.ActorStatus.Faulted, turn.Status);
        Assert.Equal(Native.INativeStepState.RefusedCode, (string?)turn.Output!["Code"]);
        Assert.Contains("'Nowhere'", (string?)turn.Output["Message"], StringComparison.Ordinal);
        Assert.Equal(1, turn.Native.Variables["Total"]!.GetValue<int>());
    }

    [Fact]
    public async Task A_capture_of_the_same_variable_wins_over_the_scripts_write()
    {
        var turn = await RunAsync(Sequence("root", Script("both", "variables.Answer = 1; return 2;", captures: [Capture("result", "Answer")])),
            Variable("v-answer", "Answer"));

        Assert.Equal(Contract.ActorStatus.Finished, turn.Status);
        Assert.Equal(2, turn.Native.Variables["Answer"]!.GetValue<int>());
    }

    [Fact]
    public async Task A_null_written_to_a_number_variable_meets_its_null_contract()
    {
        var turn = await RunAsync(Sequence("root", Script("clear", "variables.Count = null;")), Variable("v-count", "Count", 3, "Int32"));

        Assert.Equal(Contract.ActorStatus.Faulted, turn.Status);
        Assert.Equal("VF-ACT-004", (string?)turn.Output!["Code"]);
        Assert.Equal(3, turn.Native.Variables["Count"]!.GetValue<int>());
    }

    [Fact]
    public async Task Under_DefaultOnNull_a_null_written_to_a_number_variable_writes_its_default()
    {
        var turn = await RunAsync(Sequence("root", Script("clear", "variables.Count = null;")), new WorkflowValuePolicies(DefaultOnNull: true),
            Variable("v-count", "Count", 3, "Int32"));

        Assert.Equal(Contract.ActorStatus.Finished, turn.Status);
        Assert.Equal(0, turn.Native.Variables["Count"]!.GetValue<int>());
    }

    [Fact]
    public async Task A_read_of_a_variable_this_host_refuses_faults_the_step_even_when_the_script_catches_it()
    {
        // 'Temp' is a container's own variable, which this host does not map: the candidate keeps its refusal.
        var plan = new ScriptBodyReadPlan("Script", "JavaScript", new Dictionary<string, VariableExpressionParameterBinding>(),
            new VariableReadFallback([new("Temp", "root", "v-temp"), new("Total", WorkflowScope, "v-total")]));
        var script = Node("read", Types.RunJavaScript,
            [Literal("Script", "variables.Total = 2; try { return variables[name()]; } catch (e) { throw new Error('other'); } function name() { return 'Temp'; }", "String")],
            metadata: new Dictionary<string, string>
            {
                [RuntimeMetadataKeys.ScriptResultInputKey] = "Script",
                [RuntimeMetadataKeys.ScriptBodyReadPlan] = plan.Serialize(),
                [RuntimeMetadataKeys.MayWriteEveryVisibleVariable] = "true",
            });
        var root = Sequence("root", script);

        var turn = await RunAsync(root, Variable("v-total", "Total", 1, "Int32"));

        Assert.Equal(Contract.ActorStatus.Faulted, turn.Status);
        Assert.Equal(Native.INativeStepState.RefusedCode, (string?)turn.Output!["Code"]);
        Assert.Contains("'Temp'", (string?)turn.Output["Message"], StringComparison.Ordinal);
        Assert.Equal(1, turn.Native.Variables["Total"]!.GetValue<int>());
    }

    [Fact]
    public async Task A_script_sets_the_workflow_output_correlation_id_and_instance_name()
    {
        var root = Sequence("root", Script("state",
            "workflowState.setOutput('Result', 42); workflowState.setCorrelationId('order-7'); workflowState.setInstanceName('Order 7');" +
            " return workflowState.getOutput('Result') + workflowState.getCorrelationId().length + workflowState.getInstanceName().length;", captures: [Capture("result", "Echo")]),
            SetOutput("echo", "echo", VariableRead("value", "v-echo")));

        var turn = await RunAsync(root, Variable("v-echo", "Echo"));

        Assert.Equal(Contract.ActorStatus.Finished, turn.Status);
        Assert.Equal(42, turn.Output!["Result"]!.GetValue<int>());
        // The script read back what it set within the same step.
        Assert.Equal(56, turn.Output["echo"]!.GetValue<int>());
        Assert.Equal("order-7", turn.Labels[Native.NativeLabels.CorrelationId]);
        Assert.Equal("Order 7", turn.Labels[Native.NativeLabels.InstanceName]);
    }

    [Fact]
    public async Task A_script_that_faults_sets_no_output_or_label()
    {
        var turn = await RunAsync(Sequence("root", Script("state",
            "workflowState.setOutput('Result', 42); workflowState.setCorrelationId('order-7'); throw new Error('boom');")));

        Assert.Equal(Contract.ActorStatus.Faulted, turn.Status);
        Assert.False(turn.Labels.ContainsKey(Native.NativeLabels.CorrelationId));
        Assert.False(turn.Native.Variables.ContainsKey("output"));
    }

    [Fact]
    public async Task A_computed_outcome_from_a_variable_outside_the_listed_set_selects_the_catch_all()
    {
        // The shape the Elsa 3 converter gives setOutcome(variables.decision) on a node listing Approved and Rejected.
        const string source =
            "let __p;\nfunction __elsa3SetOutcome(outcome) { __p = [outcome]; }\n" +
            "function __elsa3RouteOutcomes(outcomes) { if (outcomes === undefined) return undefined; const known = [\"Approved\",\"Rejected\"]; " +
            "return outcomes.map(outcome => known.includes(outcome) ? outcome : \"Unlisted outcome\"); }\n" +
            "__elsa3SetOutcome(variables.decision);\nreturn complete(undefined, __elsa3RouteOutcomes(__p));";
        var script = Node("script", Types.RunJavaScript,
            [Literal("Script", source, "String"), Literal("PossibleOutcomes", new[] { "Approved", "Rejected", "Unlisted outcome" }, "Object")],
            metadata: new Dictionary<string, string>
            {
                [RuntimeMetadataKeys.ScriptResultInputKey] = "Script",
                [RuntimeMetadataKeys.MayWriteEveryVisibleVariable] = "true",
            });

        var turn = await RunAsync(Sequence("root", script), Variable("v-decision", "decision", "Escalated", "String"));

        Assert.True(turn.Status == Contract.ActorStatus.Finished, turn.Output?.ToJsonString());
    }

    [Fact]
    public async Task A_refused_instance_name_leaves_both_labels_unchanged()
    {
        NativeTurn.RefusedLabel.Value = Native.NativeLabels.InstanceName;
        try
        {
            var turn = await RunAsync(Sequence("root", Script("state", "workflowState.setCorrelationId('order-7'); workflowState.setInstanceName('Order 7');")));

            Assert.Equal(Contract.ActorStatus.Faulted, turn.Status);
            Assert.Equal("workflow.label.refused", (string?)turn.Output!["Code"]);
            Assert.Empty(turn.Labels);
            Assert.Empty(turn.ScalarLabelWrites);
        }
        finally
        {
            NativeTurn.RefusedLabel.Value = null;
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_adapter_without_atomic_labels_rejects_the_pair_before_any_scalar_write(bool correlationFirst)
    {
        const string correlation = "workflowState.setCorrelationId('order-7');";
        const string name = "workflowState.setInstanceName('Order 7');";
        var script = (correlationFirst ? correlation + name : name + correlation) + "workflowState.setOutput('Result', 42);";
        var turn = await RunWithAdapterAsync(Sequence("root", Script("state", script)), null, false);

        Assert.Equal(Contract.ActorStatus.Faulted, turn.Status);
        Assert.Equal("workflow.label.refused", (string?)turn.Output!["Code"]);
        Assert.Empty(turn.ScalarLabelWrites);
        Assert.Empty(turn.Labels);
        Assert.False(turn.Native.Variables.ContainsKey("output"));

        var correlationOnly = await RunWithAdapterAsync(Sequence("root", Script("state", correlation)), null, false);
        Assert.Equal(Contract.ActorStatus.Finished, correlationOnly.Status);
        Assert.Equal(Native.NativeLabels.CorrelationId, Assert.Single(correlationOnly.ScalarLabelWrites));
        Assert.Equal("order-7", correlationOnly.Labels[Native.NativeLabels.CorrelationId]);

        var nameOnly = await RunWithAdapterAsync(Sequence("root", Script("state", name)), null, false);
        Assert.Equal(Contract.ActorStatus.Finished, nameOnly.Status);
        Assert.Equal(Native.NativeLabels.InstanceName, Assert.Single(nameOnly.ScalarLabelWrites));
        Assert.Equal("Order 7", nameOnly.Labels[Native.NativeLabels.InstanceName]);
    }

    [Fact]
    public async Task A_blank_correlation_id_over_the_size_limit_clears_the_label_as_Set_Correlation_Id_does()
    {
        var turn = await RunAsync(Sequence("root", Script("state", "workflowState.setCorrelationId(' '.repeat(2000));")));

        Assert.Equal(Contract.ActorStatus.Finished, turn.Status);
        Assert.Null(turn.Labels.GetValueOrDefault(Native.NativeLabels.CorrelationId));
    }

    [Fact]
    public async Task A_refused_write_faults_the_step_even_when_the_script_catches_it()
    {
        var turn = await RunAsync(Sequence("root", Script("write", "variables.Total = 2; try { setVariable('Nope', 1); } catch (e) { }")),
            Variable("v-total", "Total", 1, "Int32"));

        Assert.Equal(Contract.ActorStatus.Faulted, turn.Status);
        Assert.Equal(Native.INativeStepState.RefusedCode, (string?)turn.Output!["Code"]);
        Assert.Equal(1, turn.Native.Variables["Total"]!.GetValue<int>());
    }

    [Fact]
    public async Task A_correlation_id_that_is_not_text_faults_the_step_and_sets_no_label()
    {
        var turn = await RunAsync(Sequence("root", Script("state", "variables.Count = 4; workflowState.setCorrelationId(42);")),
            Variable("v-count", "Count", 3, "Int32"));

        Assert.Equal(Contract.ActorStatus.Faulted, turn.Status);
        Assert.False(turn.Labels.ContainsKey(Native.NativeLabels.CorrelationId));
        Assert.Equal(3, turn.Native.Variables["Count"]!.GetValue<int>());
    }

    [Fact]
    public async Task Under_Fault_a_scripts_read_modify_write_is_no_lost_update()
    {
        // FR-003: a script's writes meet the node's lost-update mode. An inline script reads and writes in one turn, so no
        // other step commits between its read and its write (ADR 0090 decision 7): even a strict node never faults on it.
        var strict = Node("add", Types.RunJavaScript, [Literal("Script", "variables.Count = variables.Count + 1;", "String")],
            metadata: new Dictionary<string, string>
            {
                [RuntimeMetadataKeys.ScriptResultInputKey] = "Script",
                [RuntimeMetadataKeys.MayWriteEveryVisibleVariable] = "true",
                [RuntimeMetadataKeys.LostUpdateMode] = RuntimeMetadataKeys.LostUpdateModeFault,
            });

        var turn = await RunAsync(Sequence("root", strict, Script("again", "variables.Count = variables.Count + 1;")),
            Variable("v-count", "Count", 3, "Int32"));

        Assert.Equal(Contract.ActorStatus.Finished, turn.Status);
        Assert.Equal(5, turn.Native.Variables["Count"]!.GetValue<int>());
    }

    [Theory]
    [InlineData("setVariable('total', 8);")]
    [InlineData("const key = 'to' + 'tal'; setVariable(key, 8);")]
    [InlineData("variables.total = variables.total + 1;")]
    public async Task A_placed_script_writes_its_own_variable_without_touching_a_shadowed_caller_variable(string write)
    {
        var inner = PlacedScript("bump", "if (variables.total !== 7 || variables.Outer !== undefined) throw Error('scope'); " +
            write + " if (variables.total !== 8) throw Error('staged write');");
        var root = Sequence("root",
            MappingStructureTests.Graph("approve", out _, inner: inner),
            SetOutput("approved", "approved", VariableRead("value", "v-out")));

        var turn = await RunAsync(root, Variable("v-out", "out"), Variable("v-shadow", "total", 90, "Int32"),
            Variable("v-outer", "Outer", 5, "Int32"));

        Assert.True(turn.Status == Contract.ActorStatus.Finished, turn.Output?.ToJsonString());
        Assert.Equal(8, turn.Output!["approved"]!.GetValue<int>());
        Assert.Equal(90, turn.Native.Variables["total"]!.GetValue<int>());
        Assert.Equal(5, turn.Native.Variables["Outer"]!.GetValue<int>());
    }

    [Fact]
    public async Task A_placed_script_cannot_write_its_callers_variable()
    {
        var root = Sequence("root", MappingStructureTests.Graph("approve", out _, inner: PlacedScript("reach", "variables.Outer = 1;")));

        var turn = await RunAsync(root, Variable("v-out", "out"), Variable("v-outer", "Outer", 5, "Int32"));

        Assert.Equal(Contract.ActorStatus.Faulted, turn.Status);
        Assert.Equal(Native.INativeStepState.RefusedCode, (string?)turn.Output!["Code"]);
        Assert.Equal(5, turn.Native.Variables["Outer"]!.GetValue<int>());
    }

    private static ExecutableNode PlacedScript(string id, string source)
    {
        // Placement describes occurrence-specific access using the closed body's fallback marker and no root write pin.
        var plan = new ScriptBodyReadPlan("Script", "JavaScript", new Dictionary<string, VariableExpressionParameterBinding>(),
            new VariableReadFallback([]));
        return Node(id, Types.RunJavaScript, [Literal("Script", source, "String")], metadata: new Dictionary<string, string>
        {
            [RuntimeMetadataKeys.ScriptResultInputKey] = "Script",
            [RuntimeMetadataKeys.ScriptBodyReadPlan] = plan.Serialize(),
        });
    }

    [Fact]
    public async Task A_script_in_a_reusable_activitys_body_has_no_workflow_state()
    {
        // Placement refuses a direct use there (VF-STATE-002); an indirect one reaches a capability that refuses every call.
        var root = Sequence("root", MappingStructureTests.Graph("approve", out _, inner: Script("reach", "const m = 'setCorrelationId'; workflowState[m]('x');")));

        var turn = await RunAsync(root, Variable("v-out", "out"));

        Assert.Equal(Contract.ActorStatus.Faulted, turn.Status);
        Assert.Equal(Native.INativeStepState.RefusedCode, (string?)turn.Output!["Code"]);
        Assert.False(turn.Labels.ContainsKey(Native.NativeLabels.CorrelationId));
        Assert.False(MapPrototype(Executable(root, Variable("v-out", "out"))).Nodes["reach"].Script!.WorkflowState);
    }

    [Fact]
    public void A_script_node_maps_its_pinned_names_and_the_loops_read_only_names()
    {
        var plan = new ScriptBodyReadPlan("Script", "JavaScript", new Dictionary<string, VariableExpressionParameterBinding>
        {
            ["variables.Total"] = new(WorkflowScope, "v-total", ExpressionParameterSurfaces.Variables),
        });
        var script = Node("read", Types.RunJavaScript, [Literal("Script", "return variables.Total + variables.currentItem;", "String")],
            metadata: new Dictionary<string, string> { [RuntimeMetadataKeys.ScriptResultInputKey] = "Script", [RuntimeMetadataKeys.ScriptBodyReadPlan] = plan.Serialize() });
        var root = Node("loop", Types.ForEach, [Literal("Collection", new[] { 1 })], Structure("elsa.foreach.structure", new { body = "read" }),
            [Slot("ForEach.Body", script)]);

        var workflow = MapPrototype(Executable(root, Variable("v-total", "Total", 1, "Int32")));

        var access = workflow.Nodes["read"].Script!;
        Assert.Equal(new Native.HostVariableRead("Total", "Total"), access.Variables[0]);
        Assert.Contains(access.Variables, read => read is { Name: "currentItem", Variable: "currentItem" });
        Assert.Contains("currentItem", access.ReadOnly);
        Assert.False(access.WorkflowState);
        // A node whose script uses no workflow state gets none.
        Assert.Null(MapPrototype(Executable(Sequence("plain", Node("js", Types.RunJavaScript, [Literal("Script", "return 1;", "String")]))))
            .Nodes["js"].Script);
    }

    // A Run JavaScript node as publication compiles one whose body may write any visible variable and use workflowState.
    private static Elsa.Workflows.Runtime.Core.Models.ExecutableNode Script(string id, string source, Elsa.Workflows.Runtime.Core.Models.RuntimeOutputCapture[]? captures = null) =>
        Node(id, Types.RunJavaScript, [Literal("Script", source, "String")], captures: captures, metadata: new Dictionary<string, string>
        {
            [RuntimeMetadataKeys.ScriptResultInputKey] = "Script",
            [RuntimeMetadataKeys.MayWriteEveryVisibleVariable] = "true",
            ["accessesWorkflowState"] = "true",
        });

    private Task<NativeTurn> RunAsync(Elsa.Workflows.Runtime.Core.Models.ExecutableNode root, params Elsa.Workflows.Runtime.Core.Models.RuntimeVariableDeclaration[] variables) =>
        RunAsync(root, null, variables);

    private Task<NativeTurn> RunAsync(Elsa.Workflows.Runtime.Core.Models.ExecutableNode root, WorkflowValuePolicies? policies,
        params Elsa.Workflows.Runtime.Core.Models.RuntimeVariableDeclaration[] variables) =>
        RunWithAdapterAsync(root, policies, true, variables);

    private async Task<NativeTurn> RunWithAdapterAsync(Elsa.Workflows.Runtime.Core.Models.ExecutableNode root, WorkflowValuePolicies? policies,
        bool supportsLabelPair, params Elsa.Workflows.Runtime.Core.Models.RuntimeVariableDeclaration[] variables)
    {
        var executable = Executable(root, variables);
        var workflow = MapRegisteredScript(policies is null ? executable : WithValuePolicies(executable, policies), _provider);
        var options = MappedRunTests.GraphOutputOptions();
        options = new FixtureNativeOptions
        {
            ValidateGraphOutput = options.ValidateGraphOutput,
            RunRegisteredLeaf = ScriptFixtureRunner(_provider),
        };
        return await NativeTurn.StartAsync(workflow, options, supportsLabelPair: supportsLabelPair);
    }
}
