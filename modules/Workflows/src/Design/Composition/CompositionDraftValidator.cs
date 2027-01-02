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
                if (requirement.Contract != node.Contract || node.Node.Structure is not { } structure ||
                    structure.Kind != requirement.Structure.Kind || structure.SchemaVersion != requirement.Structure.SchemaVersion)
                {
                    errors.Add(new(node.Node.NodeId, "Composition/Incomplete",
                        $"Cannot verify slot '{rule.Slot}' against the installed activity contract."));
                    continue;
                }

                foreach (var child in node.Children.Where(child => child.Slot == rule.Slot))
                {
                    var assessment = inspector.Analysis.Inspect(child, inspected).Results[rule.Definition.Key];
                    if (assessment.Effective == rule.Expected) continue;
                    errors.Add(Diagnostic(child, rule, assessment));
                }
            }
        }
        return errors;
    }

    private static ValidationError Diagnostic(Occurrence child, SlotRequirement rule, Assessment assessment)
    {
        var disputed = assessment.Effective == Answer.Unknown && assessment.HasConflict;
        var status = assessment.Effective != Answer.Unknown ? "Violation" : disputed ? "Conflict" : "Unknown";
        var evidence = assessment.Evidence.FirstOrDefault(e =>
            disputed ? e.Conflict : e.Fact.Value == assessment.Effective);
        var path = evidence?.Path ?? child.Path;
        var reason = evidence?.Fact.Reason ?? assessment.Intrinsic.Reason;
        return new(child.Node.NodeId, $"Composition/{status}/{assessment.Key}",
            $"Slot '{rule.Slot}' requires '{rule.Definition.DisplayName}' to be {rule.Expected}. {path} — {reason}");
    }
}
