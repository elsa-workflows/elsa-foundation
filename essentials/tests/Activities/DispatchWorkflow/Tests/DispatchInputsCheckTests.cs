using System.Text.Json;
using Elsa.Activities.DispatchWorkflow.Design.Services;
using Elsa.Activities.DispatchWorkflow.Runtime.Constants;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Expressions.Core.Models;
using Elsa.Primitives.Models;
using Elsa.Serialization.Testing;
using Elsa.Workflows.Design.Core.Models;
using Elsa.Workflows.Publishing.Core.Models;
using Elsa.Workflows.Runtime.Services.Executables;
using Elsa.Workflows.Runtime.Services.Values;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Elsa.Activities.DispatchWorkflow.Tests;

/// <summary>Publication refuses child inputs that the named workflow does not accept (spec 1255 FR-010).</summary>
public sealed class DispatchInputsCheckTests
{
    private static readonly DateTimeOffset Now = new(2026, 7, 16, 12, 0, 0, TimeSpan.Zero);
    private static readonly WorkflowDeclaredInput Count = new("count", new TypeReference("Int32"), true);

    [Theory]
    [InlineData("""{"count":1}""", null)]
    [InlineData("""{"count":1,"secret-name":"secret-value"}""", "not declared")]
    [InlineData("""{"count":1," ":"value"}""", "cannot be blank")]
    [InlineData("""{"count":1,"count":2}""", "more than once")]
    [InlineData("{}", "was not supplied")]
    [InlineData("null", "was not supplied")]
    [InlineData("""{"count":"not-an-integer"}""", "incompatible")]
    [InlineData("[]", "must be a JSON object")]
    public async Task Literal_inputs_must_match_the_named_workflows_contract(string inputs, string? refusal)
    {
        var node = Dispatch(Literal("Inputs", JsonDocument.Parse(inputs).RootElement));

        if (refusal is null)
        {
            var contribution = await CheckAsync(node, Count);
            Assert.Empty(contribution.NodeMetadata);
            Assert.Empty(contribution.Dependencies);
            return;
        }

        var error = await Assert.ThrowsAsync<ArgumentException>(() => CheckAsync(node, Count));
        Assert.Contains(refusal, error.Message, StringComparison.Ordinal);
        Assert.Contains("'dispatch'", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("secret-value", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_dispatch_inside_a_bulk_dispatch_slot_is_checked_too()
    {
        var bulk = Node("bulk", BulkDispatchWorkflowsConstants.ActivityType, [],
            new ExecutableChildSlot(BulkDispatchWorkflowsConstants.DispatchSlotName, [Dispatch()]));

        var error = await Assert.ThrowsAsync<ArgumentException>(() => CheckAsync(bulk, Count));

        Assert.Contains("was not supplied", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Inputs_given_by_an_expression_are_checked_when_the_step_runs()
    {
        await CheckAsync(Dispatch(Expression("Inputs")), Count);

        // The contract itself is still read, so an unknown type is refused before the parent is published.
        var error = await Assert.ThrowsAsync<ArgumentException>(() =>
            CheckAsync(Dispatch(Expression("Inputs")), new WorkflowDeclaredInput("count", new TypeReference("Extension.Unknown"), true)));
        Assert.Contains("unknown type alias", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_target_given_by_an_expression_is_not_checked()
    {
        var node = Node("dispatch", DispatchWorkflowConstants.ActivityType,
            [Expression("WorkflowDefinitionId"), Literal("Inputs", JsonSerializer.SerializeToElement(new { anything = 1 }))]);

        await CheckAsync(node, Count);
    }

    private static async Task<ExecutableCompilationContribution> CheckAsync(ExecutableNode root, params WorkflowDeclaredInput[] declared)
    {
        var child = new WorkflowExecutable(
            new WorkflowExecutableIdentity("child-artifact", "child", "child-version", "1.0.0", "sha256:child"),
            Node("child-root", "Test.Root", []), new Dictionary<string, WorkflowExecutableResumeTarget>(), Now, new Dictionary<string, string>(),
            new WorkflowExecutableInputContract(WorkflowExecutableInputContract.CurrentVersion, declared), [], IncidentStrategyBuiltIns.FaultReference);
        var executables = new InMemoryWorkflowExecutableStore();
        var references = new InMemoryWorkflowExecutableSourceReferenceStore();
        await executables.SaveAsync(child);
        await references.SaveAsync(new("child-source", "child-artifact", "WorkflowDefinitionVersion", "child-version", "1.0.0", "child", "child-version",
            "1.0.0", Now, Now, WorkflowExecutableReferenceScope.Published));

        var types = SerializationServices.TypeRegistry();
        types.RegisterType(typeof(int), "Int32");
        types.RegisterType(typeof(JsonElement), "Any");
        var check = new DispatchInputsCheck(references, executables, new WorkflowExecutableInputValidator(types), new FakeTimeProvider(Now));
        return await check.GetContributionAsync(new ExecutableCompilationContext(
            new WorkflowExecutableCompileRequest("parent-version", WorkflowExecutableReferenceScope.Published, Now, Now, null, "artifact-"),
            new WorkflowExecutableCompileSource("parent", "parent-version", "1.0.0", WorkflowDefinitionState.Empty, "WorkflowDefinitionVersion",
                "parent-version", "1.0.0"),
            root));
    }

    private static ExecutableNode Dispatch(params RuntimeInputBinding[] inputs) =>
        Node("dispatch", DispatchWorkflowConstants.ActivityType,
            [Literal("WorkflowDefinitionId", JsonSerializer.SerializeToElement("child")), .. inputs]);

    private static ExecutableNode Node(string id, string type, IEnumerable<RuntimeInputBinding> inputs, params ExecutableChildSlot[] slots) =>
        new(id, id, type, "1.0.0",
            new RuntimeActivityDescriptor("test", RuntimeActivityDescriptor.InitialSchemaVersion, JsonSerializer.SerializeToElement(new { })),
            inputs.ToDictionary(input => input.InputKey), new Dictionary<string, RuntimeOutputCapture>(), new Dictionary<string, string>(), slots);

    private static RuntimeInputBinding Literal(string key, JsonElement value) =>
        new(key, new ValueTypeDescriptor("Any"), ValueProtectionPolicy.InstanceInline, RuntimeInputBindingSource.Literal,
            literal: ValueEnvelope.Inline(new ValueTypeDescriptor("Any"), value, ValueProtectionPolicy.InstanceInline));

    private static RuntimeInputBinding Expression(string key) =>
        new(key, new ValueTypeDescriptor("Any"), ValueProtectionPolicy.InstanceInline, RuntimeInputBindingSource.Expression,
            expression: new RuntimeExpressionBinding("JavaScript", "computed()"));
}
