using Elsa.Workflows.Engine.Model;
using Xunit;

namespace Elsa.Workflows.Engine.Hosting.Tests;

/// <summary>A job that nothing waits for has all the time to find a worker.</summary>
public sealed class DetachedJobTests
{
    [Fact]
    public async Task It_waits_in_its_pool_without_expiring()
    {
        var model = new DetachedRegisteredWork((_, _, _) => throw new InvalidOperationException("The job is still in the queue."), _ => "mail");

        var turn = await StartAsync(model);

        Assert.True(turn.JobTimeouts[DetachedRegisteredWork.JobKey] > TimeSpan.FromDays(3650));
        var restored = Assert.Single(model.RestoreWaits(turn.Instance, turn.State).Jobs);
        Assert.Equal("mail", turn.JobPools[DetachedRegisteredWork.JobKey]);
        Assert.Equal("mail", restored.Pool);
        Assert.True(restored.Deadline - turn.Now > TimeSpan.FromDays(3650).TotalMilliseconds);
    }

    private static Task<NativeTurn> StartAsync(DetachedRegisteredWork model) => NativeTurn.StartAsync(model,
        DetachedRegisteredWork.Start(new("run-1", new("send-invoice", null, "node-1", "wait-1", "effect-1", TimeSpan.FromMinutes(5)))));
}
