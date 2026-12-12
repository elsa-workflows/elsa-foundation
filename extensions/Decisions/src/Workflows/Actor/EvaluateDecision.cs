using System.ComponentModel;
using System.Text.Json.Nodes;
using Elsa.Activities.Runtime.Core.Attributes;
using Elsa.Activities.Runtime.Core.Models;
using Elsa.Decisions.Core;
using Elsa.Persistence.Core.Contracts;
using Elsa.Persistence.Core.Models;
using Microsoft.Extensions.DependencyInjection;
using Native = Kernel.Native;

namespace Elsa.Decisions.Workflows.Runtime.Activities;

/// <summary>The published Evaluate Decision contract. Actor Foundation executes it from the exact compiled executable.</summary>
// Preserve the previous declaring assembly's category in existing catalog hashes.
[Category("Runtime")]
[Activity("Elsa.EvaluateDecision", Icon = "TableProperties")]
[ActivityOutcome("Done")]
[ActivityOutcome("NoMatch")]
[ActivityOutcome("Refused")]
[ActivitySideEffectProfile(SideEffectProfile.ReplaySafe)]
[RefusesSecretBinding(nameof(Decision), SecretBindingRefusalReason.FixedAtPublish)]
[RefusesSecretBinding(nameof(Inputs), SecretBindingRefusalReason.EchoedToOutput)]
public sealed class EvaluateDecision : Activity<DecisionEvaluation>, Native.IScopedRegisteredLeaf
{
    public const string ActivityType = "Elsa.EvaluateDecision";

    [ActivityInput(UIHint = "decision-version"), Required]
    public string Decision { get; set; } = string.Empty;

    [ActivityInput(DefaultValue = "{}", DefaultSyntax = "Object")]
    public Dictionary<string, DecisionValue> Inputs { get; set; } = new(StringComparer.Ordinal);

    [ActivityInput(DefaultValue = "1000000", DefaultSyntax = "Literal")]
    public int OperationBudget { get; set; } = 1_000_000;

    protected override ValueTask<ActivityTransition<DecisionEvaluation>> ExecuteAsync(ActivityExecutionContext context) =>
        throw new NotSupportedException("Evaluate Decision requires execution through the Actor Foundation workflow model.");

    bool Native.IScopedRegisteredLeaf.ReadsInput(string key) => key == nameof(Inputs);

    async ValueTask<Native.Transition> Native.IScopedRegisteredLeaf.ExecuteAsync(Native.NativeHostedCall call,
        IServiceProvider services, string? admittedConnectionTenant, CancellationToken cancellationToken)
    {
        var input = call.Inputs[nameof(Inputs)];
        if (call.ExactStart is not { } start || services.GetService<Native.INativeDecisions>() is not { } evaluator)
            return Fault("decisions.authority-unavailable", "This decision requires an authenticated workflow start and an exact executable.");
        if (input is not (null or JsonObject))
            return Fault("decisions.inputs-invalid", "Decision inputs must be an object.");
        // Refuse the wrong partition before dispatch, including when a shell supplies its own evaluator.
        if (services.GetService<IPersistenceAccessContextAccessor>()?.Current is not
            { AccessPolicy: PersistenceAccessPolicy.Ordinary, Scope.Value: var tenant } || tenant != start.Tenant)
            return Fault("decisions.invalid-pin", "The decision invocation belongs to another tenant.");

        var result = await evaluator.EvaluateAsync(new(start.Artifact, start.ExecutableSelection, call.Node,
            start.Tenant, start.SubjectId, Decision, (JsonObject?)input ?? [], OperationBudget), cancellationToken);
        if (result.Fault is { } fault)
            return new(Native.TransitionKind.Fault, Fault: fault);
        return result.Outcome == "Cancelled"
            ? new(Native.TransitionKind.Cancel, Outcome: "Cancelled",
                Fault: new Native.ActivityFault("cancelled", "Decision evaluation was cancelled."))
            : new(Native.TransitionKind.Complete, result.Value?.DeepClone(), result.Outcome)
                { HasExplicitNullResult = result.Value is null };
    }

    private static Native.Transition Fault(string code, string message) =>
        new(Native.TransitionKind.Fault, Fault: new Native.ActivityFault(code, message));
}
