using Elsa.Activities.Design.Core.Models;
using Elsa.Primitives.Models;
using Elsa.Workflows.Design.Core.Models;
using Elsa3.Models;

namespace Elsa3.Mapping.Conversion;

/// <summary>
/// The Elsa 4 result of converting one Elsa 3 definition. For a reusable workflow it also carries what the graph
/// manifest and activity contract need. Explicit source-authored positions for nodes retained in <see cref="State"/>
/// are carried separately in <see cref="Layout"/>.
/// </summary>
/// <param name="State">The converted workflow state.</param>
/// <param name="BoundaryOutcomes">The reusable activity's contract outcomes, in ordinal reference-key order.</param>
/// <param name="OutcomeMappings">The graph's outcome mappings: for a reusable workflow the root's Done to the boundary's, or
/// none where the root may complete without a Done. Collection import then gives the body a root that has one.</param>
public sealed record Elsa3ConvertedDefinition(
    WorkflowDefinitionState State,
    IReadOnlyList<ActivityOutcomeContract> BoundaryOutcomes,
    IReadOnlyList<Elsa3GraphOutcomeMapping> OutcomeMappings)
{
    public IReadOnlyList<Elsa3ConvertedNodePosition> Layout { get; init; } = [];

    /// <summary>
    /// The incident strategy of a run that started a reusable workflow by its id, when the request asks for it
    /// (<see cref="Elsa3ConversionRequest.AlsoAsWorkflow"/>). The activity itself has none.
    /// </summary>
    public IncidentStrategyReference? StartedIncidentStrategy { get; init; }

    /// <summary>The alias of the activation strategy of such a run, as <see cref="StartedIncidentStrategy"/>.</summary>
    public string? StartedActivationStrategy { get; init; }
}

/// <summary>A graph outcome mapping: when the entry completes with the source outcome, the boundary completes with the target.</summary>
public sealed record Elsa3GraphOutcomeMapping(string SourceOutcomeReferenceKey, string BoundaryOutcomeReferenceKey);
