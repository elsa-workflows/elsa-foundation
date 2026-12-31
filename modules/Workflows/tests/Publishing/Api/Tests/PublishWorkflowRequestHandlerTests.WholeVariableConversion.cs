using System.Text.Json;
using Elsa.Activities.Design.Core.Models;
using Elsa.Activities.Sequence.Models;
using Elsa.Primitives.Models;
using Elsa.Workflows.Design.Core.Models;
using Elsa.Workflows.Design.Validations.Core.Models;
using Elsa.Workflows.Publishing.Core.Models;
using Elsa.Workflows.Publishing.Core.Requests;
using Elsa.Workflows.Publishing.Services;
using Elsa.Workflows.Runtime.Core.Constants;
using Elsa.Workflows.Runtime.Core.Models;
using Xunit;
using ArgumentValue = Elsa.Expressions.Core.Models.ArgumentValue;
using VariableDefinition = Elsa.Expressions.Core.Models.VariableDefinition;
using VariableReference = Elsa.Expressions.Core.Models.VariableReference;
using SequenceActivity = Elsa.Activities.Sequence.Activities.Sequence;

namespace Elsa.Workflows.Publishing.Api.Tests;

public sealed partial class PublishWorkflowRequestHandlerTests
{
    public static IEnumerable<object[]> WholeVariablePublicationCases =>
        from scoped in new[] { false, true } from intent in WholeVariableConversionTests.ConversionIntents select new object[] { scoped, intent };

    public static IEnumerable<object[]> WholeVariableAutoCases =>
        WholeVariableConversionTests.DefaultRequests.Select(request => new object[] { request });

    public static IEnumerable<object[]> WholeVariableIntrinsicCases =>
        WholeVariableConversionTests.ConversionIntents.Select(request => new object[] { request });

    [Theory]
    [MemberData(nameof(WholeVariablePublicationCases))]
    public async Task A_whole_variable_conversion_refuses_publication_before_any_write(bool scoped, string intent)
    {
        var read = new ArgumentState("Text", global::Elsa.Expressions.Core.Models.ArgumentValue.FromClr(new VariableReference("customer", scoped ? "sequence" : "workflow"), "Variable"),
            null, null, null, null, WholeVariableConversionTests.Request(intent));
        var variable = new VariableDefinition("customer", "Customer", new TypeReference("String"), null, null);
        var root = scoped
            ? SequenceNode("sequence", [Node("consumer", read)]) with
            {
                Structure = new(SequenceActivity.StructureKind, SequenceActivity.StructureSchemaVersion,
                    JsonSerializer.SerializeToElement(new SequenceAuthoredStructure([Node("consumer", read)], [variable]), Elsa.Serialization.Core.JsonBaseline.Options))
            }
            : Node("consumer", read);
        var version = WorkflowVersion(root);
        version.State = version.State! with { Variables = scoped ? [] : [variable] };
        var authored = JsonSerializer.Serialize(version.State);
        var before = await CountPublishWritesAsync();

        var exception = await Assert.ThrowsAsync<WorkflowExecutableCompilationException>(() =>
            Handler(version, _writeLineActivity, _sequenceActivity).Handle(new PublishWorkflow(version.Id), CancellationToken.None));

        var refusal = Assert.IsType<ValueConversionPublicationException>(exception.InnerException);
        Assert.Equal(ValueConversionRejectionReason.VariableSourceContractUnknown, refusal.ReasonCode);
        Assert.Equal(new ValueConversionBindingContext("consumer", "Text", ValueConversionBindingKind.Input), refusal.Binding);
        Assert.Null(refusal.SourceType);
        Assert.Null(refusal.SourceRepresentation);
        Assert.Equal(before, await CountPublishWritesAsync());
        Assert.Null(await _activationAuthority.FindAsync("definition-1", "default"));
        Assert.Equal(authored, JsonSerializer.Serialize(version.State));
    }

    [Theory]
    [MemberData(nameof(WholeVariableIntrinsicCases))]
    public async Task A_whole_variable_conversion_on_an_intrinsic_refuses_before_any_write(string intent)
    {
        var set = WholeVariableSet(WholeVariableConversionTests.Request(intent));
        var version = WorkflowVersion(set);
        version.State = version.State! with { Variables = [new VariableDefinition("counter", "Counter", new TypeReference("Int32"), null, null)] };
        var before = await CountPublishWritesAsync();

        var exception = await Assert.ThrowsAsync<WorkflowExecutableCompilationException>(() =>
            Handler(version).Handle(new PublishWorkflow(version.Id), CancellationToken.None));

        var refusal = Assert.IsType<ValueConversionPublicationException>(exception.InnerException);
        Assert.Equal(ValueConversionRejectionReason.VariableSourceContractUnknown, refusal.ReasonCode);
        Assert.Equal(new ValueConversionBindingContext("set-counter", WorkflowIntrinsicInputKeys.Value, ValueConversionBindingKind.Input), refusal.Binding);
        Assert.Equal(before, await CountPublishWritesAsync());
        Assert.Null(await _activationAuthority.FindAsync("definition-1", "default"));
    }

    [Theory]
    [MemberData(nameof(WholeVariableAutoCases))]
    public async Task A_whole_variable_with_ordinary_Auto_publishes_and_executes_its_read(string request)
    {
        var set = WholeVariableSet(WholeVariableConversionTests.Request(request));
        var version = WorkflowVersion(set);
        version.State = version.State! with { Variables = [new VariableDefinition("counter", "Counter", new TypeReference("Int32"), null, null)] };

        var publication = await Handler(version).Handle(new PublishWorkflow(version.Id), CancellationToken.None);

        var executable = Assert.IsType<WorkflowExecutable>(await _store.FindAsync(publication.ArtifactId));
        var binding = executable.RootActivity.InputBindings[WorkflowIntrinsicInputKeys.Value];
        Assert.Equal(RuntimeInputBindingSource.VariableRead, binding.Source);
        Assert.Equal(("counter", "workflow"), (binding.Variable!.VariableKey, binding.Variable.DeclaringScopeId));
        Assert.Null(binding.ConversionRequest);
        Assert.Equal(ValueConversionOperation.Identity, binding.ConversionPlan!.Operation);
        Assert.Equal(ValueConversionMode.Auto, binding.ConversionPlan.Mode);
        Assert.Equal("Int32", binding.ConversionPlan.SourceType.Alias);
    }

    private static ActivityNode WholeVariableSet(AuthoredValueConversionRequest? conversion) =>
        new("set-counter", "elsa.intrinsic.set@1",
            [new ArgumentState(WorkflowIntrinsicInputKeys.Value, ArgumentValue.FromClr(new VariableReference("counter", "workflow"), "Variable"),
                null, null, null, null, conversion)], [])
        {
            Intrinsic = new AuthoredWorkflowIntrinsic(AuthoredWorkflowIntrinsicKind.Set, new TypeReference("Int32"), new VariableReference("counter", "workflow"))
        };

    [Theory]
    [InlineData("Variable")]
    [InlineData("WorkflowRequest")]
    public async Task A_whole_read_whose_declared_type_never_fits_its_input_refuses_publication(string role)
    {
        // WriteLine's Text is a String; both sources are declared JSON arrays (spec 1228 FR-021a).
        object reference = role == "Variable" ? new VariableReference("lines", "workflow") : new { memberKey = "lines" };
        var version = WorkflowVersion(Node("consumer", new ArgumentState("Text", ArgumentValue.FromClr(reference, role), null, null, null, null)));
        version.State = version.State! with
        {
            Variables = role == "Variable" ? [new VariableDefinition("lines", "Lines", new TypeReference("JsonArray"), null, null)] : [],
            Inputs = role == "Variable" ? [] : [new InputDefinition("lines", "lines", new TypeReference("JsonArray"), null, "Lines", null, IsNullable: true)]
        };

        var exception = await Assert.ThrowsAsync<WorkflowExecutableCompilationException>(() =>
            Handler(version, _writeLineActivity).Handle(new PublishWorkflow(version.Id), CancellationToken.None));

        var refusal = Assert.IsType<ValueConversionPublicationException>(exception.InnerException);
        Assert.Equal(ValueConversionRejectionReason.JsonShapeMismatch, refusal.ReasonCode);
        Assert.Equal(new ValueConversionBindingContext("consumer", "Text", ValueConversionBindingKind.Input), refusal.Binding);
    }

    [Fact]
    public async Task A_whole_variable_that_never_fits_the_workflow_output_it_sets_refuses_publication()
    {
        var setOutput = new ActivityNode("set-report", "elsa.intrinsic.set-output@1",
        [
            new ArgumentState(WorkflowIntrinsicInputKeys.Name, ArgumentValue.FromClr("Report", "Literal"), null, null, null, null),
            new ArgumentState(WorkflowIntrinsicInputKeys.Value, ArgumentValue.FromClr(new VariableReference("lines", "workflow"), "Variable"), null, null, null, null)
        ], [])
        {
            Intrinsic = new AuthoredWorkflowIntrinsic(AuthoredWorkflowIntrinsicKind.SetOutput, new TypeReference("Any"))
        };
        var version = WorkflowVersion(setOutput);
        version.State = version.State! with
        {
            Variables = [new VariableDefinition("lines", "Lines", new TypeReference("JsonArray"), null, null)],
            Outputs = [new OutputDefinition("report", "Report", new TypeReference("JsonObject"), null, "Report", null, false)]
        };

        var exception = await Assert.ThrowsAsync<WorkflowExecutableCompilationException>(() =>
            Handler(version).Handle(new PublishWorkflow(version.Id), CancellationToken.None));

        var refusal = Assert.IsType<ValueConversionPublicationException>(exception.InnerException);
        Assert.Equal(ValueConversionRejectionReason.JsonShapeMismatch, refusal.ReasonCode);
        Assert.Equal(new ValueConversionBindingContext("set-report", WorkflowIntrinsicInputKeys.Value, ValueConversionBindingKind.Input), refusal.Binding);
    }
}
