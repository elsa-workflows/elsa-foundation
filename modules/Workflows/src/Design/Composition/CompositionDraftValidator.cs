using Elsa.Activities.Composition;
using Elsa.Workflows.Design.Core.Composition;
using Elsa.Workflows.Design.Core.Contracts;
using Elsa.Workflows.Design.Validations.Core.Contracts;
using Elsa.Workflows.Design.Validations.Core.Models;

namespace Elsa.Workflows.Design.Composition;

internal sealed class CompositionDraftValidator(ActivityInspector inspector) : IDraftValidator
{
    public async ValueTask<IEnumerable<ValidationError>> Validate(IWorkflowDefinitionDraft draft, CancellationToken cancellationToken)
    {
        if (inspector.Requirements.Count == 0 || draft.State.RootActivity is not { } root) return [];
        var tree = await inspector.ProjectAsync(root, cancellationToken);
        var errors = new List<ValidationError>();
        var inspected = new Dictionary<Occurrence, Inspection>(ReferenceEqualityComparer.Instance);
        foreach (var placement in new Placement(tree, new Context()).Walk())
        {
            cancellationToken.ThrowIfCancellationRequested();
            var node = placement.Activity;
            if (node.IncompleteReason != null)
            {
                errors.Add(new(node.Node.NodeId, "Composition/Incomplete", node.IncompleteReason));
                continue;
            }

            if (node.DefinitionId == null) continue;
            foreach (var requirement in inspector.Requirements[node.DefinitionId])
            {
                var rule = requirement.Rule;
                if (!requirement.Matches(node))
                {
                    errors.Add(new(node.Node.NodeId, "Composition/Incomplete",
                        $"Cannot verify slot '{rule.Slot}' against the installed activity contract."));
                    continue;
                }

                foreach (var child in node.Children.Where(child => child.Slot == rule.Slot))
                {
                    var assessment = inspector.Analysis.Inspect(child, inspected).Results[rule.Definition.Key];
                    if (rule.Refusal(assessment) is not { } refusal) continue;
                    errors.Add(new(child.Node.NodeId, $"Composition/{refusal.Status}/{assessment.Key}",
                        $"Slot '{rule.Slot}' requires '{rule.Definition.DisplayName}' to be {rule.Expected}. {refusal.Path ?? child.Path} — {refusal.Reason}"));
                }
            }
        }
        return errors;
    }
}
