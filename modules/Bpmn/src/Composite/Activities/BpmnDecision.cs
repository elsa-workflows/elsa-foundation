using Elsa.Activities.Bpmn.Core;
using Elsa.Workflows.Runtime.Core.Constants;

namespace Elsa.Activities.Bpmn.Activities;

/// <summary>
/// The condition of a BPMN gateway: completes with the evaluated string as its outcome name. Bind one
/// <c>BpmnDecision</c> to an exclusive or inclusive gateway and give conditional sequence flows a
/// <c>conditionOutcome</c> that the expression can produce, e.g. the JavaScript expression
/// <c>amount &gt; 1000 ? "High" : "Low"</c> with flows conditioned on <c>High</c> and <c>Low</c>.
/// </summary>
/// <remarks>
/// A blank <see cref="Outcome"/> completes with <see cref="ActivityOutcomes.Done"/>, which matches no conditional flow,
/// so the gateway takes its default flow.
/// </remarks>
[RefusesSecretBinding(nameof(Outcome), SecretBindingRefusalReason.EchoedToOutput)]
[System.ComponentModel.Category("BPMN")]
[ActivityPalette(ContainerModes = ["bpmn"], Description = "BPMN Decision is intended for a gateway in a BPMN Process.")]
[Activity(BpmnActivityIdentities.DecisionType, Icon = "GitBranch")]
public sealed class BpmnDecision : Activity<BpmnDecisionResult>
{
    /// <summary>The outcome name to complete with; conditional sequence flows match against it.</summary>
    [ActivityInput(Key = BpmnActivityIdentities.DecisionOutcomeInput)]
    public string? Outcome { get; set; }

    protected override ValueTask<ActivityTransition> ExecuteAsync(ActivityExecutionContext context)
    {
        var outcome = string.IsNullOrWhiteSpace(Outcome) ? ActivityOutcomes.Done : Outcome.Trim();
        return ValueTask.FromResult(Complete(new(outcome), outcome));
    }
}

/// <summary>The atomic result recording which outcome the decision produced.</summary>
public sealed record BpmnDecisionResult(string Outcome);
