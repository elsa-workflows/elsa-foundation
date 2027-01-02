using Elsa.Activities.Composition;
using Elsa.Workflows.Design.Core.Composition;
using Elsa.Workflows.Design.Core.Models;

namespace Elsa.Workflows.Design.Composition;

/// <summary>Evaluate the destination once, then apply its requirements to all candidates in this request.</summary>
internal sealed class ActivityPlacement(ActivityInspector inspector, RegisteredContracts contracts) : IActivityPlacement
{
    public async Task<PlacementReport> EvaluateAsync(IReadOnlyList<PlacementScope> path,
        IReadOnlyList<ActivityNode> candidates, CancellationToken cancellationToken = default)
    {
        var filters = inspector.Definitions.Select(d => new PlacementFilter(d.Key, d.DisplayName)).ToArray();
        var rules = new List<SlotRequirement>();
        var decisions = new List<PlacementDecision>(candidates.Count);
        var unresolved = false;
        foreach (var scope in path)
        {
            var owner = await inspector.ProjectAsync(scope.Owner with { Structure = null }, cancellationToken);
            var slot = contracts.Slot(owner, scope.Property);
            if (owner.DefinitionId is not { } id || slot == null)
            {
                unresolved |= owner.DefinitionId == null || inspector.Requirements.Contains(owner.DefinitionId);
                continue;
            }

            // A literal If can exclude this path from an outer rule. Local rules still apply.
            var probe = owner with { Slot = slot, Node = scope.Owner };
            var children = contracts.Children(owner with { Node = scope.Owner, Children = [probe] });
            if (children is { Count: 0 }) rules.Clear();
            foreach (var bound in inspector.Requirements[id])
            {
                if (!bound.Matches(owner with { Node = scope.Owner })) unresolved = true;
                else if (bound.Rule.Slot == slot) rules.Add(bound.Rule);
            }
        }

        foreach (var candidate in candidates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var report = await inspector.InspectAsync(candidate, cancellationToken);
            decisions.Add(Decide(report, candidate.NodeId, rules, unresolved));
        }
        var requirements = rules.Select(r => r.Description).Distinct().ToList();
        if (unresolved) requirements.Add("Could not verify the enclosing activity contract.");
        return new(filters, requirements, decisions);
    }

    private static PlacementDecision Decide(Inspection report, string id, List<SlotRequirement> rules, bool unresolved)
    {
        var facts = report.Results.Values.Select(a => new PlacementAnswer(a.Key, a.Effective.ToString())).ToArray();
        if (unresolved) return new(id, "Unknown", "The destination could not be verified.", facts);
        var guidance = new List<string>();
        foreach (var rule in rules)
        {
            var assessment = report.Results[rule.Definition.Key];
            if (rule.Refusal(assessment) is { } refusal)
                return new(id, refusal.Status, refusal.Reason, facts);
            if (assessment.Intrinsic.Condition is { } condition) guidance.Add(condition);
        }
        return guidance.Count == 0 ? new(id, "Available", null, facts)
            : new(id, "Configurable", string.Join(" ", guidance.Distinct()), facts);
    }
}
