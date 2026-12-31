using Elsa.Activities.Design.Core.Models;

namespace Elsa.Agent.Design;

/// <summary>The only outcome of an agent.</summary>
internal static class AgentOutcome
{
    public static ActivityOutcomeContract Done { get; } = new("done", "Done", true);

    public static bool IsDone(ActivityOutcomeContract? outcome) => outcome is { ReferenceKey: "done", Name: "Done", IsEmitted: true };
}
