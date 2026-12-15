extern alias ActivityContracts;

using System.Text.Json;
using Elsa.Activities.DispatchWorkflow.Runtime.Constants;
using Elsa.Activities.DispatchWorkflow.Runtime.Models;
using Elsa.Workflows.Runtime.Core.Models;
using Contracts = ActivityContracts::Elsa.Activities;

namespace Elsa.Activities.DispatchWorkflow.Runtime.Activities;

public sealed partial class DispatchWorkflow
{
    int Contracts.IStatefulActivity.StateVersion => 1;

    ValueTask<Contracts.ActivityTransition> Contracts.IStatefulActivity.ExecuteAsync(Contracts.ActivityExecutionContext context, JsonElement? start)
    {
        if (string.IsNullOrWhiteSpace(WorkflowDefinitionId))
            return ValueTask.FromResult(Fault("dispatch.input.invalid", "Select a published child workflow."));
        var request = new Contracts.RunRequest(WorkflowDefinitionId,
            Inputs is null ? null : JsonSerializer.SerializeToElement(Inputs, SerializerOptions), CorrelationId);
        return ValueTask.FromResult(WaitForCompletion
            ? new Contracts.ActivityTransition(Contracts.ActivityTransitionKind.Suspend,
                State: JsonSerializer.SerializeToElement(true), Waits: [Contracts.Wait.ForRun(request)])
            : new Contracts.ActivityTransition(Contracts.ActivityTransitionKind.Complete,
                JsonSerializer.SerializeToElement(new { status = DispatchWorkflowOutcomes.Dispatched }),
                DispatchWorkflowOutcomes.Dispatched).With(Contracts.Effect.StartRun(request, "childWorkflowExecutionId")));
    }

    ValueTask<Contracts.ActivityTransition> Contracts.IStatefulActivity.ResumeAsync(Contracts.ActivityExecutionContext context,
        JsonElement state, JsonElement? payload)
    {
        if (payload?.Deserialize<Contracts.RunEnded>(SerializerOptions) is not { RunId.Length: > 0 } child)
            return ValueTask.FromResult(Fault("dispatch.child-result.invalid", "The dispatched child has no committed terminal result."));
        var outcome = child.Status switch
        {
            "Finished" => DispatchWorkflowOutcomes.Completed,
            "Faulted" => DispatchWorkflowOutcomes.Faulted,
            "Cancelled" => DispatchWorkflowOutcomes.Cancelled,
            _ => DispatchWorkflowOutcomes.DispatchFailed
        };
        var output = outcome == DispatchWorkflowOutcomes.Completed && child.Output is { } result
            ? result
            : JsonSerializer.SerializeToElement(new Dictionary<string, JsonElement>());
        var terminal = outcome switch
        {
            DispatchWorkflowOutcomes.Completed => new DispatchWorkflowResult(child.RunId, WorkflowDispatchStatus.Completed),
            DispatchWorkflowOutcomes.Cancelled => new DispatchWorkflowResult(child.RunId, WorkflowDispatchStatus.Cancelled, DispatchWorkflowDiagnostics.Cancelled()),
            DispatchWorkflowOutcomes.Faulted when child.Terminal is { } receipt => new DispatchWorkflowResult(child.RunId, WorkflowDispatchStatus.Faulted,
                DispatchWorkflowDiagnostics.Faulted(receipt.IncidentIds, receipt.IncidentCount)),
            _ => null
        };
        // Historical children can finish without a terminal receipt. Preserve absence in that case.
        var activityResult = terminal is null
            ? JsonSerializer.SerializeToElement(new { childWorkflowExecutionId = child.RunId, status = outcome, output })
            : JsonSerializer.SerializeToElement(new DispatchWorkflowActivityResult(child.RunId, outcome, output, terminal), SerializerOptions);
        return ValueTask.FromResult(new Contracts.ActivityTransition(Contracts.ActivityTransitionKind.Complete,
            activityResult, outcome));
    }

    ValueTask<Contracts.ActivityTransition?> Contracts.IStatefulActivity.OnCancelled(Contracts.ActivityExecutionContext context, JsonElement state) =>
        ValueTask.FromResult<Contracts.ActivityTransition?>(null);

    JsonElement Contracts.IStatefulActivity.MigrateState(int fromVersion, JsonElement state) =>
        fromVersion is 0 or 1 ? JsonSerializer.SerializeToElement(true) : throw new Contracts.ActivityStateVersionException(fromVersion, 1);

    private static Contracts.ActivityTransition Fault(string code, string message) =>
        new(Contracts.ActivityTransitionKind.Fault, Fault: new Contracts.ActivityFault(code, message));
}
