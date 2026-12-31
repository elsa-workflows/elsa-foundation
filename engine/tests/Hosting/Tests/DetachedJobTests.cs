using Elsa.Workflows.Engine.Model;
using Xunit;

namespace Elsa.Workflows.Engine.Hosting.Tests;

/// <summary>A job that nothing waits for has all the time to find a worker.</summary>
public sealed class DetachedJobTests
{
    [Theory]
    [InlineData("mail", "mail")]
    [InlineData(null, "batch")]
    public async Task It_waits_in_its_own_pool_or_that_of_its_workload_class_without_expiring(string? own, string expected)
    {
        var model = new DetachedRegisteredWork((_, _, _) => throw new InvalidOperationException("The job is still in the queue."), _ => own);

        var turn = await StartAsync(model, jobPool: "batch");

        Assert.True(turn.JobTimeouts[DetachedRegisteredWork.JobKey] > TimeSpan.FromDays(3650));
        var restored = Assert.Single(model.RestoreWaits(turn.Instance, turn.State).Jobs);
        Assert.Equal(expected, turn.JobPools[DetachedRegisteredWork.JobKey]);
        Assert.Equal(expected, restored.Pool);
        Assert.True(restored.Deadline - turn.Now > TimeSpan.FromDays(3650).TotalMilliseconds);
    }

    private static Task<NativeTurn> StartAsync(DetachedRegisteredWork model, string? jobPool) => NativeTurn.StartAsync(model,
        DetachedRegisteredWork.Start(new("run-1", new("send-invoice", null, "node-1", "wait-1", "effect-1", TimeSpan.FromMinutes(5)))), jobPool);
}
