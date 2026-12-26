using Elsa.Workflows.Engine.Serving;
using Elsa.Activities.Scripting;
using Elsa.Expressions.Core.Models;
using Elsa.Primitives.Models;
using Elsa.Workflows.Runtime.Core.Constants;
using Elsa.Workflows.Runtime.Core.Models;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static Elsa.Workflows.Engine.Hosting.TestSupport.Compiled;
using Declared = Elsa.Activities;
using Native = Elsa.Workflows.Engine.Model;

namespace Elsa.Workflows.Engine.Hosting.Tests;

/// <summary>
/// Which values a run can record, and which it withholds. The step "connect" has an input that its activity marks as a
/// credential, so whatever shares a value with it must not be recorded either.
/// </summary>
public sealed class RecordableValuePlanTests
{
    private static readonly ValueProtectionPolicy Sensitive = new(DurableValueLifecycle.Instance, DurableValueStorage.Inline, isSensitive: true);

    [Fact]
    public void Only_the_protected_input_of_a_step_is_withheld()
    {
        var values = Plan(Sequence("root", Connect(Literal("Password", "p", "String"))));

        Assert.Equal(["Password"], Withheld(values.Steps["connect"].Inputs));
        Assert.Equal(["Password", "Server"], values.Steps["connect"].Inputs.Select(input => input.Key));
        // An activity answers for its own outputs: a protected input does not hide what the step returned.
        Assert.Equal(["Address"], values.Steps["connect"].Outputs.Select(output => output.Key));
        Assert.Empty(Withheld(values.Steps["connect"].Outputs));
    }

    [Fact]
    public void A_variable_that_supplies_a_protected_input_is_withheld_wherever_it_is_written_or_read()
    {
        var values = Plan(Sequence("root",
                Set("fill", "v-password", VariableRead("value", "v-source")),
                Connect(VariableRead("Password", "v-password")),
                WriteLine("log", VariableRead("text", "v-password")),
                Set("count", "v-count", Literal("value", 1, "Int32"))),
            Variable("v-source", "Source"), Variable("v-password", "Password"), Variable("v-count", "Count"));

        Assert.Equal(["v-password", "v-source"], Withheld(values.Variables.Values));
        Assert.Equal(["value"], Withheld(values.Steps["fill"].Inputs));
        Assert.Equal(["text"], Withheld(values.Steps["log"].Inputs));
        Assert.Empty(Withheld(values.Steps["count"].Inputs));
    }

    [Fact]
    public void A_variable_declared_sensitive_is_withheld_with_everything_that_copies_it()
    {
        var values = Plan(Sequence("root", Set("copy", "v-copy", VariableRead("value", "v-token"))),
            new RuntimeVariableDeclaration("v-token", "Token", new ValueTypeDescriptor("String"), Sensitive), Variable("v-copy", "Copy"));

        Assert.Equal(["v-copy", "v-token"], Withheld(values.Variables.Values));
        Assert.Equal(["value"], Withheld(values.Steps["copy"].Inputs));
    }

    [Fact]
    public void An_expression_that_reads_a_withheld_variable_is_withheld()
    {
        var values = Plan(Sequence("root",
                Connect(VariableRead("Password", "v-password")),
                WriteLine("reads", Expression("text", "JavaScript", "variables.Password.length", "String", fallback: Reads("Password", "v-password"))),
                WriteLine("other", Expression("text", "JavaScript", "variables.Count", "String", fallback: Reads("Count", "v-count")))),
            Variable("v-password", "Password"), Variable("v-count", "Count"));

        Assert.Equal(["text"], Withheld(values.Steps["reads"].Inputs));
        Assert.Empty(Withheld(values.Steps["other"].Inputs));
    }

    [Fact]
    public void A_loop_over_withheld_items_withholds_what_its_body_reads_from_them()
    {
        var values = Plan(Sequence("root",
                Connect(VariableRead("Password", "v-passwords")),
                Node("each", Types.ForEach, [VariableRead("Collection", "v-passwords")], Structure("elsa.foreach.structure", new { body = "item", iterationValues = new[] { "currentItem", "currentIndex" } }),
                    [Slot("ForEach.Body", WriteLine("item", VariableRead("text", "currentItem", scope: "each")))])),
            Variable("v-passwords", "Passwords"));

        Assert.Equal(["Collection"], Withheld(values.Steps["each"].Inputs));
        Assert.Equal(["text"], Withheld(values.Steps["item"].Inputs));
    }

    [Fact]
    public void A_loop_item_that_supplies_a_protected_input_withholds_the_loops_collection()
    {
        var values = Plan(Node("each", Types.ForEach, [VariableRead("Collection", "v-passwords")], Structure("elsa.foreach.structure", new { body = "connect", iterationValues = new[] { "currentItem", "currentIndex" } }),
                [Slot("ForEach.Body", Connect(VariableRead("Password", "currentItem", scope: "each")))]),
            Variable("v-passwords", "Passwords"));

        Assert.Equal(["v-passwords"], Withheld(values.Variables.Values));
    }

    [Fact]
    public void A_sensitive_value_that_a_reusable_activity_sets_as_its_output_is_withheld_from_its_caller()
    {
        var values = Plan(MappingStructureTests.Graph("approve", out _, outputPolicy: Sensitive), Variable("v-out", "out"));

        Assert.Contains("result", Withheld(values.Steps["approve"].Outputs));
        Assert.Equal(["v-out"], Withheld(values.Variables.Values));
    }

    [Fact]
    public void A_reusable_activity_withholds_a_value_on_both_sides_of_its_boundary()
    {
        // The body copies its input "amount" to the variable "total", and "total" to the outputs "result" and "echo".
        var values = Plan(Sequence("root",
                Connect(VariableRead("Password", "v-out")),
                MappingStructureTests.Graph("approve", out _, amount: VariableRead("amount", "v-in"))),
            Variable("v-in", "in"), Variable("v-out", "out"), Variable("v-other", "other"));

        Assert.Equal(["v-in", "v-out"], Withheld(values.Variables.Values));
        Assert.Equal(["amount"], Withheld(values.Steps["approve"].Inputs));
        Assert.Equal(["echo", "result"], Withheld(values.Steps["approve"].Outputs));
        Assert.Equal(["value"], Withheld(values.Steps["body-set"].Inputs));
    }

    [Fact]
    public void A_reusable_activity_lists_an_input_that_takes_its_default_and_withholds_it_with_what_it_supplies()
    {
        ExecutableNode Approve() => MappingStructureTests.Graph("approve", out _, bindsAmount: false);
        var plain = Plan(Sequence("root", Approve()), Variable("v-out", "out"));
        Assert.Equal([new Native.RecordableValue("amount", "amount", Withheld: false)], plain.Steps["approve"].Inputs);

        var supplies = Plan(Sequence("root", Approve(), Connect(VariableRead("Password", "v-out"))), Variable("v-out", "out"));
        Assert.Equal(["amount"], Withheld(supplies.Steps["approve"].Inputs));
    }

    [Fact]
    public void A_script_that_can_read_a_sensitive_instance_name_withholds_what_it_returns()
    {
        var executable = Executable(Sequence("root",
            Intrinsic("name", WorkflowIntrinsicKind.SetInstanceName, null, Request("value", "customer")),
            Script("return workflowState.getInstanceName();", usesWorkflowState: true)));
        var values = Plan(WithInputs(executable, new WorkflowDeclaredInput("customer", new TypeReference("String"), isRequired: true) { IsSensitive = true }));

        Assert.Equal(["result"], Withheld(values.Steps["script"].Outputs));
    }

    [Fact]
    public void Only_the_workflow_output_that_a_withheld_value_reaches_is_sensitive()
    {
        var values = Plan(Sequence("root",
                Set("copy", "v-copy", VariableRead("value", "v-token")),
                SetOutput("leak", "Leak", VariableRead("value", "v-copy")),
                SetOutput("total", "Total", Literal("value", 3, "Int32"))),
            Variable("v-copy", "Copy"), new RuntimeVariableDeclaration("v-token", "Token", new ValueTypeDescriptor("String"), Sensitive));

        Assert.True(values.IsOutputSensitive("Leak"));
        Assert.False(values.IsOutputSensitive("Total"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Every_workflow_output_is_sensitive_when_a_script_that_reads_a_withheld_value_can_set_outputs(bool usesWorkflowState)
    {
        var values = Plan(Sequence("root",
                Script("workflowState.setOutput(names.next(), variables.Token);", usesWorkflowState: usesWorkflowState),
                SetOutput("total", "Total", Literal("value", 3, "Int32"))),
            new RuntimeVariableDeclaration("v-token", "Token", new ValueTypeDescriptor("String"), Sensitive));

        Assert.Equal(usesWorkflowState, values.IsOutputSensitive("Total"));
        Assert.Equal(usesWorkflowState, values.IsOutputSensitive("Named by the script"));
    }

    [Fact]
    public void A_variable_named_output_that_holds_a_sensitive_value_is_not_the_workflows_output()
    {
        var values = Plan(Sequence("root", SetOutput("total", "Total", Literal("value", 3, "Int32"))),
            new RuntimeVariableDeclaration("v-output", "output", new ValueTypeDescriptor("String"), Sensitive));

        Assert.False(values.IsOutputSensitive("Total"));
    }

    [Fact]
    public void An_activity_that_can_set_outputs_makes_them_sensitive_when_it_receives_a_withheld_value()
    {
        var values = Plan(Sequence("root", Publish("safe", Literal("Value", "x", "String")), Publish("leaks", VariableRead("Value", "v-token"))),
            new RuntimeVariableDeclaration("v-token", "Token", new ValueTypeDescriptor("String"), Sensitive));

        Assert.True(values.IsOutputSensitive("Named by the activity"));
        Assert.False(Plan(Sequence("root", Publish("safe", Literal("Value", "x", "String")))).IsOutputSensitive("Named by the activity"));
    }

    [Fact]
    public void An_activity_that_can_read_a_sensitive_output_can_copy_it_to_every_other_output()
    {
        var values = Plan(Sequence("root", SetOutput("leak", "Leak", VariableRead("value", "v-token")), Publish("copies", Literal("Value", "x", "String"))),
            new RuntimeVariableDeclaration("v-token", "Token", new ValueTypeDescriptor("String"), Sensitive));

        Assert.True(values.IsOutputSensitive("Copy"));
    }

    [Fact]
    public void An_activity_that_can_set_the_correlation_id_supplies_the_protected_input_that_reads_it()
    {
        var correlation = new Dictionary<string, ExpressionParameterBinding> { ["id"] = new WorkflowInstanceExpressionParameterBinding(WorkflowInstanceExpressionParameterBinding.Members.CorrelationId) };
        var values = Plan(Sequence("root",
                Publish("correlate", VariableRead("Value", "v-order")),
                Connect(Expression("Password", "JavaScript", "id", "String", correlation))),
            Variable("v-order", "Order"));

        Assert.Equal(["v-order"], Withheld(values.Variables.Values));
    }

    [Fact]
    public void A_script_that_can_read_a_sensitive_output_withholds_what_it_returns()
    {
        var values = Plan(Sequence("root",
                SetOutput("leak", "Leak", VariableRead("value", "v-token")),
                Script("return workflowState.getOutput('Leak');", usesWorkflowState: true)),
            new RuntimeVariableDeclaration("v-token", "Token", new ValueTypeDescriptor("String"), Sensitive));

        Assert.Equal(["result"], Withheld(values.Steps["script"].Outputs));
    }

    [Fact]
    public void A_correlation_id_that_supplies_a_protected_input_is_withheld_where_it_is_set()
    {
        var correlation = new Dictionary<string, ExpressionParameterBinding> { ["id"] = new WorkflowInstanceExpressionParameterBinding(WorkflowInstanceExpressionParameterBinding.Members.CorrelationId) };
        var values = Plan(Sequence("root",
                Intrinsic("correlate", WorkflowIntrinsicKind.SetCorrelationId, null, VariableRead("value", "v-order")),
                Connect(Expression("Password", "JavaScript", "id", "String", correlation))),
            Variable("v-order", "Order"));

        Assert.Equal(["value"], Withheld(values.Steps["correlate"].Inputs));
        Assert.Equal(["v-order"], Withheld(values.Variables.Values));
    }

    [Fact]
    public void A_script_that_reads_a_withheld_variable_withholds_all_that_it_returns_and_can_write()
    {
        var values = Plan(Sequence("root",
                Connect(VariableRead("Password", "v-password")),
                Script("variables.Copy = variables.Password; return 1;")),
            Variable("v-password", "Password"), Variable("v-copy", "Copy"));

        Assert.Equal(["result"], Withheld(values.Steps["script"].Outputs));
        Assert.Equal(["v-copy", "v-password"], Withheld(values.Variables.Values));
    }

    [Fact]
    public void A_script_that_supplies_a_protected_input_withholds_what_it_reads()
    {
        var values = Plan(Sequence("root",
                Script("return 'Bearer ' + variables.Token;"),
                Connect(Result("Password", "script", "result"))),
            Variable("v-token", "Token"));

        Assert.Equal(["script"], Withheld(values.Steps["script"].Inputs));
        Assert.Equal(["v-token"], Withheld(values.Variables.Values));
    }

    [Fact]
    public void An_expression_that_supplies_a_protected_input_withholds_the_variables_it_can_read()
    {
        var values = Plan(Sequence("root",
                Set("fill", "v-token", Literal("value", "t", "String")),
                Connect(Expression("Password", "JavaScript", "'Bearer ' + variables[name]", "String", fallback: Reads("Token", "v-token")))),
            Variable("v-token", "Token"), Variable("v-count", "Count"));

        Assert.Equal(["v-token"], Withheld(values.Variables.Values));
        Assert.Equal(["value"], Withheld(values.Steps["fill"].Inputs));
    }

    [Fact]
    public void An_activity_that_echoes_an_input_withholds_its_result_with_that_input()
    {
        var values = Plan(Sequence("root",
                Connect(VariableRead("Password", "v-password")),
                Echo("echo", VariableRead("Value", "v-password")),
                WriteLine("log", Result("text", "echo", "$result"))),
            Variable("v-password", "Password"));

        Assert.Equal(["result"], Withheld(values.Steps["echo"].Outputs));
        Assert.Equal(["text"], Withheld(values.Steps["log"].Inputs));
    }

    [Fact]
    public void An_activity_that_echoes_an_input_withholds_that_input_with_its_result()
    {
        var values = Plan(Sequence("root",
                Echo("echo", VariableRead("Value", "v-token")),
                Connect(Result("Password", "echo", "$result"))),
            Variable("v-token", "Token"));

        Assert.Equal(["Value"], Withheld(values.Steps["echo"].Inputs));
        Assert.Equal(["v-token"], Withheld(values.Variables.Values));
    }

    [Fact]
    public void A_result_without_named_outputs_is_recorded_whole_and_no_result_is_not()
    {
        var values = Plan(Sequence("root", Echo("echo", Literal("Value", "v", "String")), WriteLine("log", Literal("text", "v", "String"))));

        Assert.Equal([new Native.RecordableValue("result", "", Withheld: false)], values.Steps["echo"].Outputs);
        Assert.Empty(values.Steps["log"].Outputs);
    }

    [Fact]
    public void A_workflow_input_marked_sensitive_is_withheld_from_the_steps_that_read_it()
    {
        var executable = Executable(Sequence("root", WriteLine("secret", Request("text", "apiKey")), WriteLine("other", Request("text", "orderId"))));
        var values = Plan(WithInputs(executable, new("apiKey", new TypeReference("String"), isRequired: true) { IsSensitive = true },
            new("orderId", new TypeReference("String"), isRequired: true)));

        Assert.Equal(["text"], Withheld(values.Steps["secret"].Inputs));
        Assert.Empty(Withheld(values.Steps["other"].Inputs));
    }

    [Fact]
    public void An_output_that_the_author_marks_sensitive_is_withheld_with_the_variable_that_captures_it()
    {
        var capture = new RuntimeOutputCapture("result", "variable:Token", new RuntimeValueTypeDescriptor("String", null, null), DurableValueLifecycle.Instance,
            DurableValueStorage.Inline, true, new Dictionary<string, string> { [RuntimeMetadataKeys.IsSensitive] = "True" });
        var values = Plan(Sequence("root", Script("return 'token';", capture)), Variable("v-token", "Token"));

        Assert.Equal(["result"], Withheld(values.Steps["script"].Outputs));
        Assert.Equal(["v-token"], Withheld(values.Variables.Values));
    }

    [Fact]
    public void A_script_in_a_workflow_without_secrets_withholds_nothing()
    {
        var values = Plan(Sequence("root", Script("return variables.Count;")),
            Variable("v-count", "Count"));

        Assert.Empty(Withheld(values.Steps.Values.SelectMany(step => step.Inputs.Concat(step.Outputs)).Concat(values.Variables.Values)));
    }

    private static VariableReadFallback Reads(string name, string variableKey) => new([new(name, WorkflowScope, variableKey)]);

    [Theory]
    [InlineData(WellKnownRuntimeDurableValueStorageDrivers.Memory)]
    [InlineData(RememberingStorageDriver.Key)]
    public void A_value_kept_outside_the_database_is_withheld_where_a_step_writes_or_reads_it_and_what_is_made_of_it_is_not(string storage)
    {
        var values = Plan(Sequence("root",
                Set("fill", "v-card", VariableRead("value", "v-source")),
                Set("copy", "v-copy", VariableRead("value", "v-card")),
                WriteLine("reads", Expression("text", "JavaScript", "variables.Card.length", "String", fallback: Reads("Card", "v-card"))),
                WriteLine("after", VariableRead("text", "v-copy"))),
            Variable("v-source", "Source"), StoredVariable(storage, "v-card", "Card"), Variable("v-copy", "Copy"));

        Assert.Equal(["v-card"], Withheld(values.Variables.Values));
        foreach (var step in new[] { "fill", "copy" }) Assert.Equal(["value"], Withheld(values.Steps[step].Inputs));
        Assert.Equal(["text"], Withheld(values.Steps["reads"].Inputs));
        Assert.Empty(Withheld(values.Steps["after"].Inputs));
    }

    [Fact]
    public void A_result_that_a_memory_only_variable_takes_is_withheld()
    {
        var values = Plan(Sequence("root",
                Node("produce", Types.Inline, [Literal("Expression", "card", "String")], captures: [Capture("$result", "Card")]),
                WriteLine("reads", Result("text", "produce", "$result"))),
            StoredVariable(WellKnownRuntimeDurableValueStorageDrivers.Memory, "v-card", "Card"));

        Assert.Equal(["result"], Withheld(values.Steps["produce"].Outputs));
        Assert.Equal(["text"], Withheld(values.Steps["reads"].Inputs));
    }

    [Fact]
    public void A_memory_only_workflow_input_and_output_are_withheld()
    {
        const string memory = WellKnownRuntimeDurableValueStorageDrivers.Memory;
        var model = Executable(Sequence("root",
            WriteLine("reads", Request("text", "Card")), WriteLine("other", Request("text", "Name")),
            SetOutput("receipt", "Receipt", Literal("value", "r", "String")), SetOutput("total", "Total", Literal("value", 1, "Int32"))));
        var values = Plan(new WorkflowExecutable(model.Identity, model.RootActivity, model.CreatedAt, model.CompatibilityMetadata,
            new(WorkflowExecutableInputContract.CurrentVersion, [new("Card", new("String"), isRequired: false) { StorageDriverKey = memory }, new("Name", new("String"), isRequired: false)]),
            model.Dependencies, model.RuntimeRequirements, model.StorageDriverRequirements, model.IncidentStrategy, model.PersistenceMode,
            model.WorkflowVariables, model.ValuePolicies, new Dictionary<string, string> { ["Receipt"] = memory }));

        Assert.Equal(["text"], Withheld(values.Steps["reads"].Inputs));
        Assert.Empty(Withheld(values.Steps["other"].Inputs));
        Assert.Equal(["value"], Withheld(values.Steps["receipt"].Inputs));
        Assert.Empty(Withheld(values.Steps["total"].Inputs));
    }

    [Fact]
    public void A_reusable_activitys_memory_only_members_are_withheld_on_both_sides_of_its_boundary()
    {
        const string memory = WellKnownRuntimeDurableValueStorageDrivers.Memory;
        var values = Plan(Sequence("root",
                MappingStructureTests.Graph("approve", out _, amount: VariableRead("amount", "v-in"), inputDriver: memory, variableDriver: memory, outputDriver: memory)),
            Variable("v-in", "in"), Variable("v-out", "out"));

        Assert.Equal(["amount"], Withheld(values.Steps["approve"].Inputs));
        Assert.Contains("result", Withheld(values.Steps["approve"].Outputs));
        Assert.Equal(["value"], Withheld(values.Steps["body-set"].Inputs));
        Assert.Empty(Withheld(values.Variables.Values));
    }

    [Fact]
    public void A_containers_memory_only_variable_is_withheld()
    {
        var structure = Structure("elsa.sequence.structure", new { activities = new[] { "assign", "reads" } }) with
        {
            ScopeDeclarations = [StoredVariable(WellKnownRuntimeDurableValueStorageDrivers.Memory, "local", "Local", null, "String")]
        };
        var values = Plan(Node("scope", Types.Sequence, structure: structure, slots: [Slot("Sequence.Activities",
            Intrinsic("assign", WorkflowIntrinsicKind.Set, new RuntimeVariableReference("local", "scope"), Literal(WorkflowIntrinsicInputKeys.Value, "card", "String")),
            WriteLine("reads", VariableRead("text", "local", "scope")))]));

        Assert.Equal([WorkflowIntrinsicInputKeys.Value], Withheld(values.Steps["assign"].Inputs));
        Assert.Equal(["text"], Withheld(values.Steps["reads"].Inputs));
    }

    private static string[] Withheld(IEnumerable<Native.RecordableValue> values) =>
        [.. values.Where(value => value.Withheld).Select(value => value.Key).Order(StringComparer.Ordinal)];

    private static Native.RecordableValues Plan(ExecutableNode root, params RuntimeVariableDeclaration[] variables) => Plan(Executable(root, variables));

    private static Native.RecordableValues Plan(WorkflowExecutable executable)
    {
        using var services = RegisteredParallelTests.Host.BuildServices(collection =>
        {
            new ActivitiesScriptingFeature().ConfigureServices(collection);
            Declared.ActivityServiceCollectionExtensions.AddActivity<ConnectActivity>(collection);
            Declared.ActivityServiceCollectionExtensions.AddActivity<EchoActivity>(collection);
            Declared.ActivityServiceCollectionExtensions.AddActivity<PublishActivity>(collection);
        });
        var registry = services.GetRequiredService<Declared.IActivityRegistry>();
        return NativeExecutableMapper.Map(executable, KernelHostCapabilities.All with { HasStorageDriver = key => key == RememberingStorageDriver.Key },
            definition: null, activityRegistry: registry).Recordable!.Value;
    }

    // Publication pins these for a script that names no variable, because its text cannot say which ones it uses.
    private static ExecutableNode Script(string text, RuntimeOutputCapture? capture = null, bool usesWorkflowState = false) => Node("script", Types.RunJavaScript, [Literal("Script", text, "String")],
        captures: capture is null ? null : [capture], metadata: new Dictionary<string, string>
        {
            [RuntimeMetadataKeys.ScriptResultInputKey] = "script",
            [RuntimeMetadataKeys.MayWriteEveryVisibleVariable] = "true",
            ["accessesWorkflowState"] = usesWorkflowState ? "true" : "false"
        });

    private static ExecutableNode Connect(RuntimeInputBinding password) =>
        Node("connect", ConnectActivity.Type, [password, Literal("Server", "db", "String")], descriptorType: Declared.ActivityRegistry.CatalogConsumer);

    private static ExecutableNode Echo(string id, RuntimeInputBinding value) =>
        Node(id, EchoActivity.Type, [value], descriptorType: Declared.ActivityRegistry.CatalogConsumer);

    private static ExecutableNode Publish(string id, RuntimeInputBinding value) =>
        Node(id, PublishActivity.Type, [value], descriptorType: Declared.ActivityRegistry.CatalogConsumer, descriptor: new { accessesWorkflowState = true });

    [Declared.Activity(Type, AccessesWorkflowState = true), Declared.Version("1.0.0")]
    private sealed class PublishActivity : Declared.Activity<bool>
    {
        internal const string Type = "Tests.Publish";

        [Declared.ActivityInput]
        public string Value { get; set; } = "";

        protected override ValueTask<Declared.ActivityTransition> ExecuteAsync(Declared.ActivityExecutionContext context) => new(Complete(true));
    }

    [Declared.Activity(Type), Declared.Version("1.0.0")]
    [Declared.RefusesSecretBinding(nameof(Value), Declared.SecretBindingRefusalReason.EchoedToOutput)]
    private sealed class EchoActivity : Declared.Activity<string>
    {
        internal const string Type = "Tests.Echo";

        [Declared.ActivityInput]
        public string Value { get; set; } = "";

        protected override ValueTask<Declared.ActivityTransition> ExecuteAsync(Declared.ActivityExecutionContext context) => new(Complete(Value));
    }

    [Declared.Activity(Type), Declared.Version("1.0.0")]
    private sealed class ConnectActivity : Declared.Activity<ConnectActivity.Connection>
    {
        internal const string Type = "Tests.Connect";

        internal sealed record Connection([property: Declared.Output] string Address);

        [Declared.ActivityInput(IsCredential = true)]
        public string Password { get; set; } = "";

        [Declared.ActivityInput]
        public string Server { get; set; } = "";

        protected override ValueTask<Declared.ActivityTransition> ExecuteAsync(Declared.ActivityExecutionContext context) => new(Complete(new Connection(Server)));
    }
}
