
namespace Elsa.AI.Core.Turns;

/// <summary>Tunables for the turn orchestrator.</summary>
public sealed class AssistantTurnOptions
{
    /// <summary>Maximum number of model/tool steps a single turn may take before it is force-completed.</summary>
    public int MaxSteps { get; set; } = 8;
}
