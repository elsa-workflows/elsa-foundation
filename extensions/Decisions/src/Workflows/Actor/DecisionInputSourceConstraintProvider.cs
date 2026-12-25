using Elsa.Activities;
using Elsa.Activities.Design.Core.Contracts;
using Elsa.Decisions.Workflows.Runtime.Activities;
using Elsa.Workflows.Design.Validations.Core.Contracts;
using Elsa.Workflows.Design.Validations.Core.Models;

namespace Elsa.Decisions.Workflows.Design;

/// <summary>Offers the selector and value sources supported by the Actor decision activity.</summary>
internal sealed class DecisionInputSourceConstraintProvider : IActivityInputSourceConstraintProvider
{
    public ValueTask<ActivityDataInputConstraint?> GetConstraintAsync(
        IActivityDefinitionVersion activityVersion,
        string inputKey,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(activityVersion);
        if (!IsEvaluateDecision(activityVersion))
            return ValueTask.FromResult<ActivityDataInputConstraint?>(null);

        ActivityDataInputConstraint? constraint = inputKey switch
        {
            nameof(EvaluateDecision.Decision) => new("Elsa.Decisions", ["Literal"], "decisions.selector-fixed-at-publication",
                "Select the decision to evaluate before publishing."),
            nameof(EvaluateDecision.Inputs) => new("Elsa.Decisions", ["Literal", "Object", "Input", "WorkflowRequest"],
                "decisions.plain-source-required", "Use a plain literal or an unprotected top-level workflow input."),
            nameof(EvaluateDecision.OperationBudget) => new("Elsa.Decisions", ["Literal", "Input", "WorkflowRequest"],
                "decisions.plain-source-required", "Use a plain literal or an unprotected top-level workflow input."),
            _ => null
        };
        return ValueTask.FromResult(constraint);
    }

    // A catalog read can return the version without its definition, so read the type that the row's descriptor names.
    private static bool IsEvaluateDecision(IActivityDefinitionVersion version) =>
        version.ConsumerKey == ActivityRegistry.CatalogConsumer &&
        version.DescriptorPayload.TryGetProperty("type", out var type) && type.ValueEquals(EvaluateDecision.ActivityType);
}
