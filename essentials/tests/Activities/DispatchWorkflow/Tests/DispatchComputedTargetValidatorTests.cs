using Elsa.Activities.DispatchWorkflow.Design.Models;
using Elsa.Activities.DispatchWorkflow.Design.Services;
using Elsa.Activities.DispatchWorkflow.Runtime.Constants;
using Elsa.Expressions.Core.Models;
using Elsa.Workflows.Design.Core.Contracts;
using Elsa.Workflows.Design.Core.Models;
using Elsa.Workflows.Design.Core.Services;
using Elsa.Workflows.Design.Validations.Core.Models;
using Xunit;
using DispatchWorkflowActivity = Elsa.Activities.DispatchWorkflow.Runtime.Activities.DispatchWorkflow;

namespace Elsa.Activities.DispatchWorkflow.Tests;

/// <summary>Spec 1255 FR-017: the author of a target given by an expression is warned, and not stopped.</summary>
public sealed class DispatchComputedTargetValidatorTests
{
    private const string DispatchVersion = "activity-version-dispatch";
    private const string LeafVersion = "activity-version-leaf";

    private readonly DispatchComputedTargetValidator _validator = new(
        new DefaultActivityStructureService([]),
        new TypeKeyActivityCatalog()
            .Add(DispatchVersion, typeof(DispatchWorkflowActivity).FullName!)
            .Add(LeafVersion, "Test.Leaf"));

    [Theory]
    [InlineData("JavaScript")]
    [InlineData("Variable")]
    [InlineData("Input")]
    public async Task A_target_given_by_an_expression_is_a_warning_at_the_input(string syntax)
    {
        var finding = Assert.Single(await ValidateAsync(Dispatch("dispatch-1", "return getAcmeSettings().handlerId;", syntax)));

        Assert.Equal(ValidationSeverities.Warning, finding.Severity);
        Assert.Equal(DispatchWorkflowDiagnostics.ComputedTargetFindingType, finding.Type);
        Assert.Equal("dispatch-1/inputs/WorkflowDefinitionId", finding.Path);
        // The three things the author takes on: reach, version, nothing checked at publication.
        Assert.Contains("(1) Reach.", finding.Message, StringComparison.Ordinal);
        Assert.Contains("(2) Version.", finding.Message, StringComparison.Ordinal);
        Assert.Contains("(3) Nothing is checked at publication.", finding.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("getAcmeSettings", finding.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Literal")]
    [InlineData("literal")]
    [InlineData("")]
    // Object compiles to a literal, a secret reference is refused at publication, Default leaves the input unbound.
    [InlineData("Object")]
    [InlineData("Secret")]
    [InlineData("Default")]
    public async Task A_target_that_is_not_an_expression_has_no_finding(string syntax) =>
        Assert.Empty(await ValidateAsync(Dispatch("dispatch-1", "acme-handle-order", syntax)));

    [Fact]
    public async Task A_dispatch_without_a_target_has_no_finding() =>
        Assert.Empty(await ValidateAsync(new ActivityNode("dispatch-1", DispatchVersion, [], [])));

    [Fact]
    public async Task A_dispatch_inside_a_bulk_dispatch_slot_is_warned_about_too()
    {
        // FR-014, FR-021: the converter puts a bulk dispatch's computed target on the DispatchWorkflow in its slot.
        var validator = new DispatchComputedTargetValidator(
            new DefaultActivityStructureService([new BulkDispatchWorkflowsStructureHandler()]),
            new TypeKeyActivityCatalog()
                .Add(DispatchVersion, typeof(DispatchWorkflowActivity).FullName!)
                .Add("activity-version-bulk", typeof(Runtime.Activities.BulkDispatchWorkflows).FullName!));
        var bulk = new ActivityNode("bulk", "activity-version-bulk", [], [], new ActivityNodeStructure(
            BulkDispatchWorkflowsConstants.StructureKind,
            BulkDispatchWorkflowsConstants.StructureSchemaVersion,
            System.Text.Json.JsonSerializer.SerializeToElement(
                new BulkDispatchWorkflowsAuthoredStructure(Dispatch("bulk.dispatch", "return getAcmeSettings().handlerId;", "JavaScript"), null, null),
                new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web))));

        var findings = await validator.Validate(new StubDraft(new WorkflowDefinitionState([], bulk, [], [], null)), CancellationToken.None);

        Assert.Equal("bulk.dispatch/inputs/WorkflowDefinitionId", Assert.Single(findings).Path);
    }

    [Fact]
    public async Task Another_activity_with_an_input_of_the_same_name_has_no_finding() =>
        Assert.Empty(await ValidateAsync(Dispatch("leaf-1", "return 1;", "JavaScript") with { ActivityVersionId = LeafVersion }));

    private async Task<IReadOnlyList<ValidationError>> ValidateAsync(ActivityNode root) =>
        [.. await _validator.Validate(new StubDraft(new WorkflowDefinitionState([], root, [], [], null)), CancellationToken.None)];

    private static ActivityNode Dispatch(string nodeId, string value, string syntax) =>
        new(nodeId, DispatchVersion,
            [new ArgumentState(nameof(DispatchWorkflowActivity.WorkflowDefinitionId), ArgumentValue.FromClr(value, syntax), null, null, null, null)],
            []);

    private sealed class StubDraft(WorkflowDefinitionState state) : IWorkflowDefinitionDraft
    {
        public string Id => "draft-1";
        public string WorkflowDefinitionId => "wf-1";
        public WorkflowDefinitionState State { get; } = state;
        public DateTimeOffset CreatedAt => DateTimeOffset.UnixEpoch;
        public DateTimeOffset LastModifiedAt => DateTimeOffset.UnixEpoch;
    }
}
