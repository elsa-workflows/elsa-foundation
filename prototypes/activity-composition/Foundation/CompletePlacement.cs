using Elsa.Activities.Design.Core.Reconciliation;
using Elsa.Workflows.Design.Validations.Core.Models;

namespace Innovation.ActivityComposition.Foundation;

/// <summary>Checks only placement. The graph provider still owns outcome and graph-body validation.</summary>
public static class CompletePlacement
{
    public const string Boundary = "elsa.reusable-activity-boundary";
    private static readonly string Definition = ActivityCatalogStableIds.DefinitionId("Elsa.Complete")!;

    public static RequirementCheck Check(Placement root) => root.Check(Definition, Boundary);

    public static IEnumerable<ValidationError> Diagnostics(RequirementCheck check) =>
        check.Missing.Select(activity => new ValidationError(
            activity.Node.NodeId,
            "Graph/CompleteOutsideGraph",
            $"Complete node '{activity.Node.NodeId}' ends the reusable activity it sits in, so it can only be placed inside a reusable activity's body."));
}
