using System.Text.Json;
using Elsa.Activities;
using Elsa.Decisions.Workflows.Runtime;
using Elsa.Decisions.Workflows.Runtime.Activities;
using Elsa.Workflows.Runtime.Core.Models;

namespace Elsa.Decisions.Workflows.Actor;

internal static class DecisionPreExecution
{
    internal static readonly ActivityPreExecutionCheck Registration = new(Check)
    {
        LiteralInputKeys = [nameof(EvaluateDecision.Decision)],
        MetadataKeys = [ExecutableDecisionPinMetadata.HistoricalKey, ExecutableDecisionPinMetadata.BehavioralKey]
    };

    private static ActivityFault? Check(ActivityPreExecutionContext context)
    {
        if (context.Bindings.Values.Any(binding => binding.IsProtected))
            return Republish();

        if (context.PlainLiterals.GetValueOrDefault(nameof(EvaluateDecision.Decision)) is not { ValueKind: JsonValueKind.String } selector ||
            selector.GetString() is not { Length: > 0 } selection || ExecutableDecisionPinMetadata.Read(context.CompiledMetadata) is not { } serialized)
            return InvalidPin();

        if (context.Bindings.Values.Any(binding => binding.Source != ActivityInputSource.Literal &&
            (context.IsInClosedScope || binding.Source != ActivityInputSource.WorkflowInput)))
            return new("decisions.inputs-invalid", "Use a plain literal or an unprotected workflow input for Evaluate Decision.");

        if (context.Bindings.Values.Any(binding => binding.Source == ActivityInputSource.WorkflowInput) &&
            !ExecutableDecisionPinMetadata.HasVerifiedWorkflowInputs(context.CompiledMetadata, selection))
            return Republish();

        try { return DecisionWorkflowPin.Parse(serialized).Selection == selection ? null : InvalidPin(); }
        catch (DecisionInvocationException) { return InvalidPin(); }
    }

    private static ActivityFault InvalidPin() =>
        new("decisions.invalid-pin", "Evaluate Decision needs an exact published decision selection.");

    private static ActivityFault Republish() =>
        new("decisions.republish-required", "Republish the workflow to verify the decision input sources.");
}
