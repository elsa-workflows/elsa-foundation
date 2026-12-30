namespace Elsa.Workflows.Engine.Simulation;

internal static class FoundationValueChecks
{
    internal static async Task Run(Action<bool, string> check)
    {
        await RecordedContributionChecks.Run(check);
        await ActorValueChecks.Run(check);
    }
}
