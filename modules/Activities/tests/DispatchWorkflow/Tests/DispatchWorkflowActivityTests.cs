using Elsa.Activities.DispatchWorkflow.Design;
using Elsa.Activities.DispatchWorkflow.Runtime.Constants;
using Elsa.Primitives.Models;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Elsa.Activities.DispatchWorkflow.Tests;

/// <summary>What the module's two activities declare through the public registration contract.</summary>
public sealed class DispatchWorkflowActivityTests
{
    [Fact]
    public void Dispatch_Workflow_declares_a_workflow_reference_three_outputs_and_five_outcomes()
    {
        var descriptor = Descriptor("Elsa.DispatchWorkflow");

        Assert.Equal(ActivityKind.Waiting, descriptor.Kind);
        Assert.Equal(["WorkflowDefinitionId", "Inputs", "WaitForCompletion", "CorrelationId"],
            descriptor.Inputs.OrderBy(input => input.Order).Select(input => input.Key));
        var target = Assert.Single(descriptor.Inputs, input => input.WorkflowReference);
        Assert.Equal(("WorkflowDefinitionId", true, DispatchWorkflowConstants.WorkflowDefinitionOptionsKey), (target.Key, target.Required, target.OptionsProvider));
        // The activity keeps these with the committed request, so none may hold a secret.
        Assert.Equal(["CorrelationId", "Inputs", "WorkflowDefinitionId"], descriptor.Inputs
            .Where(input => input.SecretBindingRefusal == SecretBindingRefusalReason.PersistedByActivity).Select(input => input.Key).Order(StringComparer.Ordinal));
        // The stored terminal result is not an output (spec 1245 FR-004).
        Assert.Equal([("ChildWorkflowExecutionId", true), ("Output", false), ("Status", true)],
            descriptor.Outputs.Select(output => (output.Key, output.IsRequired)).Order());
        Assert.Equal(["Cancelled", "Completed", "DispatchFailed", "Dispatched", "Faulted"], descriptor.Outcomes.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Bulk_Dispatch_Workflows_declares_three_single_slots_and_an_operator_retry_choice()
    {
        var descriptor = Descriptor("Elsa.BulkDispatchWorkflows");

        Assert.Equal(ActivityKind.Composite, descriptor.Kind);
        Assert.Equal(["Items", "RetryFailedItems"], descriptor.Inputs.Select(input => input.Key).Order(StringComparer.Ordinal));
        Assert.Equal(
        [
            ("BulkDispatchWorkflows.Dispatch", "dispatch", ActivityChildSlotCardinalities.Single),
            ("BulkDispatchWorkflows.ChildCompleted", "childCompleted", ActivityChildSlotCardinalities.Single),
            ("BulkDispatchWorkflows.ChildFaulted", "childFaulted", ActivityChildSlotCardinalities.Single)
        ], descriptor.Slots.Select(slot => (slot.Key, slot.Property, slot.Cardinality)));
    }

    private static ActivityDescriptor Descriptor(string type)
    {
        var services = new ServiceCollection();
        new DispatchWorkflowDesignFeature().ConfigureServices(services);
        using var provider = services.BuildServiceProvider();
        return Assert.Single(provider.GetServices<ActivityRegistration>(), registration => registration.Descriptor.Type == type).Descriptor;
    }
}
