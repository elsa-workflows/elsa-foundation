using Elsa.Activities.Composition;
using System.Text.Json;
using Elsa.Activities.DispatchWorkflow.Runtime.Constants;
using Elsa.Activities.DispatchWorkflow.Runtime.Models;
using Elsa.Primitives.Models;

namespace Elsa.Activities.DispatchWorkflow.Runtime.Activities;

/// <summary>
/// Starts a published workflow as a child run. A literal target is the version pinned when the parent was published; a
/// target given by an expression is the version published when the step runs (spec 1255).
/// </summary>
[
    ActivityOutcome(DispatchWorkflowOutcomes.Dispatched),
    ActivityOutcome(DispatchWorkflowOutcomes.Completed),
    ActivityOutcome(DispatchWorkflowOutcomes.Faulted),
    ActivityOutcome(DispatchWorkflowOutcomes.Cancelled),
    ActivityOutcome(DispatchWorkflowOutcomes.DispatchFailed)
]
// The chosen id is kept with the committed request, for a literal and for an expression alike (spec 1255 FR-012).
[RefusesSecretBinding(nameof(WorkflowDefinitionId), SecretBindingRefusalReason.PersistedByActivity)]
[RefusesSecretBinding(nameof(Inputs), SecretBindingRefusalReason.PersistedByActivity)]
[RefusesSecretBinding(nameof(CorrelationId), SecretBindingRefusalReason.PersistedByActivity)]
[Characteristic<MayHaveExternalEffects>(false, "No direct external effect.")]
[Characteristic<MayStartWorkflow>(true, "Requests a separate workflow run.")]
[DispatchSuspensionAttribute]
[Activity(DispatchWorkflowConstants.ActivityType, Icon = "SendToBack")]
public sealed class DispatchWorkflow : StatefulActivity<DispatchWorkflowActivityResult, ActivityUnit, RunEnded>
{
    private static readonly JsonElement NoOutput = JsonSerializer.SerializeToElement(new { });

    [ActivityInput(
        Key = nameof(WorkflowDefinitionId),
        Order = 0,
        UIHint = ActivityInputUIHints.Dropdown,
        OptionsProvider = DispatchWorkflowConstants.WorkflowDefinitionOptionsKey,
        Description = DispatchWorkflowDiagnostics.ComputedTargetFieldNote,
        WorkflowReference = true)]
    [Required]
    public string WorkflowDefinitionId { get; set; } = null!;

    [ActivityInput(Key = nameof(Inputs), Order = 10)]
    public IReadOnlyDictionary<string, JsonElement>? Inputs { get; set; }

    [ActivityInput(Key = nameof(WaitForCompletion), Order = 20, DefaultValue = "false", DefaultSyntax = "Literal")]
    public bool WaitForCompletion { get; set; }

    [ActivityInput(Key = nameof(CorrelationId), Order = 40)]
    public string? CorrelationId { get; set; }

    protected override ValueTask<ActivityTransition> ExecuteAsync(ActivityExecutionContext context, RunEnded? start)
    {
        // The engine refuses an id that names no published workflow, a blank one included.
        var request = new RunRequest(WorkflowDefinitionId.Trim(), Inputs is null ? null : JsonSerializer.SerializeToElement(Inputs), CorrelationId);
        if (WaitForCompletion)
            return ValueTask.FromResult(Suspend(ActivityUnit.Value, Wait.ForRun(request)));

        // The engine writes the child's run id into the result when it commits the start.
        return ValueTask.FromResult(Complete(new(ChildWorkflowExecutionId: "", DispatchWorkflowOutcomes.Dispatched), DispatchWorkflowOutcomes.Dispatched)
            .With(Effect.StartRun(request, "childWorkflowExecutionId")));
    }

    protected override ValueTask<ActivityTransition> ResumeAsync(ActivityExecutionContext context, ActivityUnit state, RunEnded? child)
    {
        if (child is not { RunId.Length: > 0 })
            return ValueTask.FromResult(Fault("dispatch.child-result.invalid", "The dispatched child has no committed terminal result."));

        var outcome = child.Status switch
        {
            "Finished" => DispatchWorkflowOutcomes.Completed,
            "Faulted" => DispatchWorkflowOutcomes.Faulted,
            "Cancelled" => DispatchWorkflowOutcomes.Cancelled,
            _ => DispatchWorkflowOutcomes.DispatchFailed
        };
        var output = outcome == DispatchWorkflowOutcomes.Completed ? child.Output ?? NoOutput : NoOutput;
        return ValueTask.FromResult(Complete(new(child.RunId, outcome, output, child.Terminal), outcome));
    }
}

internal sealed class DispatchSuspensionAttribute : CharacteristicDeclarationAttribute
{
    public override BooleanCharacteristic Definition { get; } = new MaySuspend();

    public override Fact Inspect(ICharacteristicInputs inputs) =>
        inputs.Boolean(nameof(DispatchWorkflow.WaitForCompletion), whenMissing: false) switch
        {
            false => new(Answer.No, "Dispatch returns without waiting for the child run.")
                { Condition = "Keep Wait for Completion off." },
            true => new(Answer.Yes, "WaitForCompletion is true. Dispatch waits for the child run."),
            null => new(Answer.Yes, "WaitForCompletion could be true at runtime.")
        };
}
