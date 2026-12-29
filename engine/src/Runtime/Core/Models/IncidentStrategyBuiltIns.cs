using Elsa.Primitives.Models;

namespace Elsa.Workflows.Runtime.Core.Models;

/// <summary>Stable identities and discovery descriptors for the built-in incident strategies.</summary>
public static class IncidentStrategyBuiltIns
{
    public static readonly IncidentStrategyReference FaultReference = new("Fault", "1");
    public static readonly IncidentStrategyReference ContinueWithIncidentsReference = new("ContinueWithIncidents", "1");

    public static readonly IncidentStrategyDescriptor Fault =
        new(FaultReference, "Fault", "When an activity fails, the run ends as faulted. Other branches first go on until they finish or have to wait.");

    public static readonly IncidentStrategyDescriptor ContinueWithIncidents =
        new(ContinueWithIncidentsReference, "Continue with incidents", "When an activity fails, the run records an incident and goes on. A sequence takes its next step, a flowchart follows only its other branches, and a loop starts no new round.");
}
