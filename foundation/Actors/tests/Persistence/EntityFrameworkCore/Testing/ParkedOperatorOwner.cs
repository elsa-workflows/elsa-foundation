namespace Elsa.Actors.Persistence.EntityFrameworkCore.Testing;

/// <summary>Drive individual steps of a production owner during the race between a poll and a park clear.</summary>
public static class ParkedOperatorOwner
{
    public static int DefaultPollLimit => new WorkerOptions().PollLimit;
    public static int MaxAttempts => new WorkerOptions().MaxAttempts;
    public static IReadOnlyList<int> ClaimedPartitions(this OwnerDriver owner) => owner.Worker.ClaimedPartitions();
    public static void RunTurn(this OwnerDriver owner, string instance) => owner.Worker.RunTurn(instance);
}
