using Elsa.Activities.Design.Core.Reconciliation;

namespace Elsa.Workflows.Design.Composition.Tests;

/// <summary>Checks only placement. The graph provider still owns outcome and graph-body validation.</summary>
internal static class CompletePlacement
{
    public const string Boundary = "elsa.reusable-activity-boundary";
    private static readonly string Definition = ActivityCatalogStableIds.DefinitionId("Elsa.Complete")!;

    public static RequirementCheck Check(Placement root) => root.Check(Definition, Boundary);
}
