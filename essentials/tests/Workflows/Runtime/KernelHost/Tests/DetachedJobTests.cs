using Kernel.Native;
using Xunit;

namespace Elsa.Workflows.Runtime.KernelHost.Tests;

/// <summary>A job that nothing waits for has all the time to find a worker, and a limited time to run.</summary>
public sealed class DetachedJobTests
{
    [Fact]
    public async Task It_does_not_expire_in_the_queue()
    {
        var model = new DetachedRegisteredWork((_, _, _) => throw new InvalidOperationException("The job is still in the queue."));

        var turn = await StartAsync(model, TimeSpan.FromMinutes(5));

        Assert.True(turn.JobTimeouts[DetachedRegisteredWork.JobKey] > TimeSpan.FromDays(3650));
        var restored = Assert.Single(model.RestoreWaits(turn.Instance, turn.State).Jobs);
        Assert.True(restored.Deadline - turn.Now > TimeSpan.FromDays(3650).TotalMilliseconds);
    }

    [Fact]
    public async Task It_fails_when_an_attempt_runs_out_of_time()
    {
        var told = new TaskCompletionSource();
        var model = new DetachedRegisteredWork(async (_, _, token) =>
        {
            using var registration = token.Register(told.SetResult);
            await Task.Delay(Timeout.Infinite, CancellationToken.None);
            return null;
        });
        var turn = await StartAsync(model, TimeSpan.FromMilliseconds(20));
        var (key, arguments) = Assert.Single(turn.Jobs);

        await Assert.ThrowsAsync<TimeoutException>(async () =>
            await model.ExecuteJobAsync(new NativeTurn.Job(turn.Instance.Ref, key, arguments), CancellationToken.None));

        await told.Task.WaitAsync(TimeSpan.FromSeconds(10));
    }

    private static Task<NativeTurn> StartAsync(DetachedRegisteredWork model, TimeSpan timeLimit) => NativeTurn.StartAsync(model,
        DetachedRegisteredWork.Start(new("run-1", new("send-invoice", null, "node-1", "wait-1", "effect-1"), timeLimit)));
}
