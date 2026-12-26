using Elsa.Activities.Bpmn.Core;
using Elsa.Workflows.Runtime.Core.Constants;

namespace Elsa.Activities.Bpmn.Activities;

/// <summary>
/// A BPMN 2.0 process: an authored graph of events, gateways and sequence flows whose tasks are the workflow activities
/// in the <c>Bpmn.Activities</c> slot.
/// </summary>
/// <remarks>The workflow engine does not run BPMN yet (#2907), so a process can be authored but not published.</remarks>
[RefusesSecretBinding(nameof(CanStartWorkflow), SecretBindingRefusalReason.FixedAtPublish)]
[System.ComponentModel.Category("BPMN")]
[Activity(BpmnActivityIdentities.ProcessType, Icon = "Workflow")]
[TriggerActivity]
[ActivityStructure(BpmnActivityIdentities.StructureKind, BpmnActivityIdentities.StructureSchemaVersion, Mode = "bpmn", SupportsScopedVariables = true)]
[ActivityChildSlot(BpmnActivityIdentities.ActivitiesSlotName, "activities", "Activities", ActivityChildSlotCardinalities.Many)]
[ActivityOutcome(ActivityOutcomes.Done)]
public sealed class BpmnProcess : CompositeActivity
{
    internal const string Unavailable = "This host cannot execute BPMN activities on the workflow engine. Choose a workflow activity instead.";

    /// <summary>
    /// Whether an event-defined start event may start a new workflow. A process bound as a child inside another workflow
    /// or process sets it to <c>false</c>.
    /// </summary>
    [ActivityInput(Key = BpmnActivityIdentities.CanStartWorkflowInput, DisplayName = "Start new workflows", Description = "Allow event-defined start events to start new workflow instances. When off, this process can still run inside an existing workflow.", DefaultValue = "true")]
    public bool CanStartWorkflow { get; set; } = true;

    public override void Execute(CompositeContext context) => throw new NotSupportedException(Unavailable);

    public override void OnChildCompleted(CompositeContext context, ChildCompleted child) =>
        throw new NotSupportedException(Unavailable);
}
