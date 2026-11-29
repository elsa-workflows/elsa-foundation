using Xunit;

namespace Elsa.Workflows.Runtime.KernelHost.Tests;

public sealed class KernelRunCompletionSignalsTests
{
    [Fact]
    public async Task A_commit_wakes_only_the_current_waiters_for_the_exact_tenant_and_actor()
    {
        var signals = new KernelRunCompletionSignals();
        using var first = signals.Subscribe("tenant", "actor")!;
        using var second = signals.Subscribe("tenant", "actor")!;
        using var otherTenant = signals.Subscribe("other", "actor")!;
        using var otherActor = signals.Subscribe("tenant", "other")!;
        Assert.Same(first.Signal, second.Signal);

        signals.Pulse("tenant", "actor");

        await Task.WhenAll(first.Signal, second.Signal).WaitAsync(TimeSpan.FromSeconds(2));
        Assert.False(otherTenant.Signal.IsCompleted);
        Assert.False(otherActor.Signal.IsCompleted);
        using var next = signals.Subscribe("tenant", "actor")!;
        Assert.False(next.Signal.IsCompleted);
        signals.Pulse("tenant", "actor");
        await next.Signal.WaitAsync(TimeSpan.FromSeconds(2));
    }

    [Fact]
    public async Task Cancellation_of_one_wait_leaves_the_shared_signal_and_capacity_can_be_reused()
    {
        var signals = new KernelRunCompletionSignals();
        var waiting = Enumerable.Range(0, 512).Select(_ => signals.Subscribe("tenant", "actor")!).ToArray();
        Assert.All(waiting, registration => Assert.NotNull(registration));
        Assert.Null(signals.Subscribe("tenant", "different"));
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => waiting[0].Signal.WaitAsync(cancelled.Token));
        waiting[0].Dispose();
        waiting[0].Dispose();
        using var admitted = signals.Subscribe("tenant", "different")!;
        Assert.NotNull(admitted);
        Assert.False(waiting[1].Signal.IsCompleted);
        signals.Pulse("tenant", "actor");
        await waiting[1].Signal.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.False(admitted.Signal.IsCompleted);
        foreach (var registration in waiting) registration.Dispose();
    }
}
