using Elsa.Activities.Scripting.Activities;
using Elsa.Expressions;
using Elsa.Serialization.Core;
using Elsa.Serialization.Testing;
using Microsoft.Extensions.DependencyInjection;
using System.Text.Json;
using Elsa.Activities.Design.Core.Models;
using Elsa.Activities.Runtime.Core.Attributes;
using Elsa.Activities.Runtime.Core.Abstractions;
using Elsa.Activities.Runtime.Core.Models;
using Elsa.Activities.Testing;
using Elsa.Expressions.Core.Models;
using Elsa.Expressions.JavaScript;
using Elsa.Expressions.JavaScript.Jint;
using Elsa.Primitives.Models;
using Elsa.Serialization.SystemText;
using Elsa.Workflows.Design.Core.Models;
using Elsa.Workflows.Runtime.Core.Models;
using Xunit;

namespace Elsa.Activities.Behavioral;

public sealed class NullPolicyAdmissionRunTests
{
    [Theory]
    [InlineData("String")]
    [InlineData("Elsa.Any")]
    [InlineData("Int32")]
    [InlineData("Boolean")]
    [InlineData("DateTime")]
    public async Task Omitted_optional_inputs_reach_JavaScript_as_null_whatever_their_type(string alias)
    {
        using var publication = new MemberReadPublicationRunTests.Publication(false, false,
            (typeof(BooleanReader), "boolean-reader", [ReaderInput()]));
        var expression = new ExpressionDefinition("JavaScript", "args.value === null", new TypeReference("Boolean"),
            new Dictionary<string, ExpressionParameterBinding> { ["value"] = new WorkflowRequestExpressionParameterBinding("value") },
            JsonSerializer.SerializeToElement(new { }), ExpressionCapabilityProfiles.BindingReadonlyV1);
        var root = new ActivityNode("reader", "boolean-reader",
            [new("Value", ArgumentValue.FromClr(expression, "JavaScript"), null, null, null, null)], []);
        var executable = await publication.Compile(root, inputs:
            [new("value", "value", new(alias), null, "Value", null, IsNullable: false)]);
        await using var harness = Harness();
        var source = await harness.PublishAsync(executable, "s2-optional-input");
        await harness.StartPublishedAsync(source, WorkflowExecutionHarness.WorkflowExecutionId,
            tenantId: WorkflowExecutionHarness.Partition.Value);
        var run = await harness.ReadRunAsync(WorkflowExecutionHarness.WorkflowExecutionId);
        run.AssertWorkflowCompleted();
        // A workflow input is authored, so it has no type default: Int32, Boolean and DateTime read null as String does.
        Assert.True(run.AssertCompleted("reader").Completion!.Result.InlineValue!.Value.GetBoolean());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Pinned_default_on_null_reaches_the_materializer_and_records_a_step_warning(bool literal)
    {
        using var publication = new MemberReadPublicationRunTests.Publication(false, false,
            (typeof(BooleanReader), "boolean-reader", [ReaderInput()]));
        var root = new ActivityNode("reader", "boolean-reader",
            [new("Value", literal ? new ArgumentValue(JsonSerializer.SerializeToElement<object?>(null), "Literal")
                : ArgumentValue.FromClr("null", "JavaScript"), null, null, null, null)], []);
        var executable = await publication.Compile(root, strategies: new()
        {
            NullHandling = new() { DefaultOnNull = true }
        });
        await using var harness = Harness();
        var run = await harness.RunAsync(executable);
        run.AssertWorkflowCompleted();
        var step = run.AssertCompleted("reader");
        Assert.False(step.Completion!.Result.InlineValue!.Value.GetBoolean());
        Assert.Contains(step.InputSnapshot!.Warnings!, warning => warning.Code == "VF-NULL-001");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_missing_member_assigned_to_a_whole_variable_faults_or_writes_explicit_null(bool policy)
    {
        var run = await RunScript("variables.discount = args.order.discount; return 1;", "String", "discount", policy, false);
        var stored = run.WorkflowState!.RootVariableFrame!.Values["discount"];
        if (policy) { run.AssertWorkflowCompleted(); Assert.Equal(ValuePresence.ExplicitNull, stored.Presence); }
        else { Assert.Equal(ActivityExecutionStatus.Faulted, run.State("script").Status); Assert.Contains("VF-UNDEF-001", run.State("script").Fault!.Message); Assert.Equal("keep", stored.InlineValue!.Value.GetString()); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_real_script_null_write_to_Int32_is_kept_as_null_under_either_policy(bool policy)
    {
        var run = await RunScript("variables.count = null; return 1;", "Int32", "count", false, policy);
        run.AssertWorkflowCompleted();
        // A variable accepts null whatever its type: no VF-ACT-004 refusal and no VF-NULL-001 substitution.
        Assert.Equal(ValuePresence.ExplicitNull, run.WorkflowState!.RootVariableFrame!.Values["count"].Presence);
        Assert.DoesNotContain(run.AssertCompleted("script").Warnings ?? [], warning => warning.Code == "VF-NULL-001");
    }

    [Theory]
    [InlineData("String")]
    [InlineData("Any")]
    [InlineData("Int32")]
    public async Task Unassigned_direct_Set_reads_null_whatever_the_type_without_assigning_source(string alias)
    {
        using var publication = new MemberReadPublicationRunTests.Publication(false, false);
        var read = new ArgumentState("value", new ArgumentValue(JsonSerializer.SerializeToElement(new { referenceKey = "source", declaringScopeId = "workflow" }), "Variable"), null, null, null, null);
        var root = new ActivityNode("set", "", [read], [])
            { Intrinsic = new(AuthoredWorkflowIntrinsicKind.Set, new(alias), new VariableReference("target", "workflow")) };
        var executable = await publication.Compile(root, variables: [new("source", "source", new(alias), null, null), new("target", "target", new(alias), null, null)]);
        Assert.Null(executable.WorkflowVariables.Single(variable => variable.Name == "source").InitialBinding);
        await using var harness = Harness();
        var run = await harness.RunAsync(executable);
        run.AssertWorkflowCompleted(); run.AssertCompleted("set");
        Assert.Equal(ValuePresence.Absent, run.WorkflowState!.RootVariableFrame!.Values["source"].Presence);
        Assert.Equal(ValuePresence.ExplicitNull, run.WorkflowState.RootVariableFrame.Values["target"].Presence);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_null_Int32_variable_bound_to_a_non_nullable_int_input_faults_or_reads_zero_under_default_on_null(bool policy)
    {
        // The variable keeps its null; the non-nullable .NET input is where a null is refused or defaulted (ADR 0045 section 2).
        using var publication = new MemberReadPublicationRunTests.Publication(false, false,
            (typeof(Int32Reader), "int32-reader", [new("Value", "Value", new("Int32"), null, "Value", null, false)]));
        var root = new ActivityNode("reader", "int32-reader", [new("Value", new ArgumentValue(JsonSerializer.SerializeToElement(new { referenceKey = "source", declaringScopeId = "workflow" }), "Variable"), null, null, null, null)], []);
        var executable = await publication.Compile(root, variables: [new("source", "source", new("Int32"), null, null)],
            strategies: new() { NullHandling = new() { DefaultOnNull = policy } });
        await using var harness = Harness();
        var run = await harness.RunAsync(executable, allowPendingWorkOnTerminalCompletion: true, allowAcceptedButFaulted: true);
        if (policy)
        {
            run.AssertWorkflowCompleted();
            var step = run.AssertCompleted("reader");
            Assert.Equal(0, step.Completion!.Result.InlineValue!.Value.GetInt32());
            Assert.Contains(step.InputSnapshot!.Warnings!, warning => warning.Code == "VF-NULL-001");
        }
        else
        {
            // Materialization refuses the input before the step starts, so the reader never runs.
            var refused = run.State("reader");
            Assert.Null(refused.StartedAt); Assert.Null(refused.Completion); Assert.Null(refused.InputSnapshot);
            Assert.True(run.DispatchReason?.Contains("VF-ACT-004", StringComparison.Ordinal) == true, run.DispatchReason);
        }
        Assert.Equal(ValuePresence.Absent, run.WorkflowState!.RootVariableFrame!.Values["source"].Presence);
    }

    public sealed class Int32Reader : Activity<int>
    {
        [ActivityInput] public int Value { get; set; }
        protected override ValueTask<ActivityTransition<int>> ExecuteAsync(ActivityExecutionContext context) => ValueTask.FromResult(ActivityTransition.Complete(Value));
    }

    [Fact]
    public async Task Unassigned_nullable_direct_input_satisfies_required_presence_without_assigning_source()
    {
        using var publication = new MemberReadPublicationRunTests.Publication(false, false,
            (typeof(NullableRequiredReader), "nullable-required", [new("Value", "Value", new("String"), null, "Value", null, IsNullable: true, IsRequired: true)]));
        var root = new ActivityNode("reader", "nullable-required", [new("Value", new ArgumentValue(JsonSerializer.SerializeToElement(new { referenceKey = "source", declaringScopeId = "workflow" }), "Variable"), null, null, null, null)], []);
        var executable = await publication.Compile(root, variables: [new("source", "source", new("String"), null, null)]);
        await using var harness = Harness();
        var run = await harness.RunAsync(executable);
        run.AssertWorkflowCompleted();
        var step = run.AssertCompleted("reader");
        Assert.Equal(ValuePresence.ExplicitNull, step.InputSnapshot!.Values["Value"].Presence);
        Assert.True(step.Completion!.Result.InlineValue!.Value.GetBoolean());
        var read = Assert.Single(step.InputSnapshot.InputReadSet!.Entries);
        Assert.Equal(("workflow", "source", 0L), (read.ScopeId, read.VariableKey, read.Version));
        Assert.Equal(ValuePresence.Absent, run.WorkflowState!.RootVariableFrame!.Values["source"].Presence);
    }

    public sealed class NullableRequiredReader : Activity<bool>
    {
        [ActivityInput] public required string? Value { get; set; }
        protected override ValueTask<ActivityTransition<bool>> ExecuteAsync(ActivityExecutionContext context) => ValueTask.FromResult(ActivityTransition.Complete(Value is null));
    }

    private static async Task<WorkflowExecutionRun> RunScript(string body, string alias, string name, bool undefinedAsNull, bool defaultOnNull)
    {
        using var publication = new MemberReadPublicationRunTests.Publication(false, false,
            (typeof(RunJavaScript), "script-version", [
                new("script", "script", new("String"), null, "Script", null, false, IsRequired: true),
                new("arguments", "arguments", new("Any"), null, "Arguments", null, true)]));
        var root = new ActivityNode("script", "script-version", [
            new("script", ArgumentValue.FromClr(body, "Literal"), null, null, null, null),
            new("arguments", new ArgumentValue(JsonSerializer.SerializeToElement(new { order = new { } }), "Literal"), null, null, null, null)], []);
        var declaration = new VariableDefinition(name, name, new(alias), null,
            new ArgumentValue(alias == "String" ? JsonSerializer.SerializeToElement("keep") : JsonSerializer.SerializeToElement(3), "Literal"));
        var executable = await publication.Compile(root, variables: [declaration], strategies: new()
            { NullHandling = new() { UndefinedAsNull = undefinedAsNull, DefaultOnNull = defaultOnNull } });
        await using var harness = Harness();
        return await harness.RunAsync(executable, allowPendingWorkOnTerminalCompletion: true, allowAcceptedButFaulted: true);
    }

    private static InputDefinition ReaderInput() => new("Value", "Value", new("Boolean"), null, "Value", null, false);
    private static WorkflowExecutionHarness Harness() => WorkflowExecutionHarness.Create()
        .WithFeature(services => new SerializationFeature().ConfigureServices(services))
        .WithFeature(services => new ExpressionsFeature().ConfigureServices(services))
        .WithFeature(services => new JavaScriptFeature().ConfigureServices(services))
        .WithFeature(services => new JintFeature().ConfigureServices(services))
        .ConfigureServices(services => services.AddSingleton<IWellKnownTypeRegistry>(Registry()))
        .Build(Enumerable.Range(1, 16).Select(index => $"s2-act-{index}"));

    private static IWellKnownTypeRegistry Registry()
    {
        var registry = SerializationServices.TypeRegistry();
        registry.RegisterType(typeof(int), "Int32");
        registry.RegisterType(typeof(DateTime), "DateTime");
        registry.RegisterType(typeof(bool), "Boolean");
        registry.RegisterType(typeof(string), "String");
        registry.RegisterType(typeof(JsonElement), "Any");
        registry.RegisterType(typeof(NullableRequiredReader), typeof(NullableRequiredReader).FullName!);
        registry.RegisterType(typeof(BooleanReader), typeof(BooleanReader).FullName!);
        registry.RegisterType(typeof(Int32Reader), typeof(Int32Reader).FullName!);
        registry.RegisterType(typeof(RunJavaScript), typeof(RunJavaScript).FullName!);
        return registry;
    }

    public sealed class BooleanReader : Activity<bool>
    {
        [ActivityInput] public bool Value { get; set; }
        protected override ValueTask<ActivityTransition<bool>> ExecuteAsync(ActivityExecutionContext context) =>
            ValueTask.FromResult(ActivityTransition.Complete(Value));
    }
}
