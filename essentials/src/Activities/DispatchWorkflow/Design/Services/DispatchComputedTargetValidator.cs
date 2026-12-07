using Elsa.Activities.Design.Core.Contracts;
using Elsa.Activities.Design.Core.Reconciliation;
using Elsa.Activities.DispatchWorkflow.Runtime.Constants;
using Elsa.Workflows.Design.Core.Contracts;
using Elsa.Workflows.Design.Core.Models;
using Elsa.Workflows.Design.Validations.Core.Contracts;
using Elsa.Workflows.Design.Validations.Core.Models;
using DispatchWorkflowActivity = Elsa.Activities.DispatchWorkflow.Runtime.Activities.DispatchWorkflow;

namespace Elsa.Activities.DispatchWorkflow.Design.Services;

/// <summary>
/// Draft validator for <c>DispatchWorkflow</c> (spec 1255 FR-017): a target given by an expression is allowed, and the
/// author is warned what that means. The finding is a warning, so it is shown while the workflow is composed and at
/// publication and blocks neither. It is raised for every such node, authored by hand or converted.
/// </summary>
internal sealed class DispatchComputedTargetValidator(
    IActivityStructureService activityStructureService,
    IActivityDefinitionLookup activityDefinitionLookup) : IDraftValidator
{
    private static readonly string DispatchDefinitionId = ActivityCatalogStableIds.DefinitionId(typeof(DispatchWorkflowActivity).FullName!)!;

    // A literal is pinned at publication, and Object compiles to a literal as well; a secret reference is refused
    // there; Default leaves the input unbound.
    private static readonly string[] NotComputed = ["Literal", "Object", "Default", "Secret"];

    public async ValueTask<IEnumerable<ValidationError>> Validate(IWorkflowDefinitionDraft draft, CancellationToken cancellationToken)
    {
        var errors = new List<ValidationError>();
        foreach (var node in Walk(draft.State.RootActivity))
        {
            var target = node.Inputs.FirstOrDefault(input =>
                StringComparer.Ordinal.Equals(input.ReferenceKey, nameof(DispatchWorkflowActivity.WorkflowDefinitionId)));
            // No syntax is a literal, as everywhere an authored input is read.
            if (target is null || !target.IsBound() || target.Value.ExpressionType is not { } type ||
                string.IsNullOrWhiteSpace(type) || NotComputed.Contains(type, StringComparer.OrdinalIgnoreCase))
                continue;
            if (!await IsDispatchAsync(node, cancellationToken))
                continue;

            errors.Add(new ValidationError(
                $"{node.NodeId}/inputs/{nameof(DispatchWorkflowActivity.WorkflowDefinitionId)}",
                DispatchWorkflowDiagnostics.ComputedTargetFindingType,
                DispatchWorkflowDiagnostics.ComputedTargetWarning(node.NodeId)) { Severity = ValidationSeverities.Warning });
        }

        return errors;
    }

    private async ValueTask<bool> IsDispatchAsync(ActivityNode node, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(node.ActivityVersionId))
            return false;
        var version = await activityDefinitionLookup.FindVersion(node.ActivityVersionId, cancellationToken);
        return StringComparer.Ordinal.Equals(version?.DefinitionId, DispatchDefinitionId);
    }

    // Iterative depth-first walk; a reference-identity visited set guards against cyclic data.
    private IEnumerable<ActivityNode> Walk(ActivityNode? root)
    {
        if (root is null)
            yield break;

        var stack = new Stack<ActivityNode>();
        stack.Push(root);
        var visited = new HashSet<ActivityNode>(ReferenceEqualityComparer.Instance);
        while (stack.Count > 0)
        {
            var node = stack.Pop();
            if (!visited.Add(node))
                continue;

            yield return node;
            foreach (var slot in activityStructureService.ProjectChildren(node))
            foreach (var child in slot.Activities)
                stack.Push(child);
        }
    }
}
