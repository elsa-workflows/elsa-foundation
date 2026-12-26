using Elsa.Locking.Core;

namespace Elsa.Locking.Tests;

public sealed class DistributedLockRunnerTests
{
    private readonly Handle _handle = new();

    [Fact]
    public async Task The_action_runs_under_the_lock()
    {
        var provider = new Provider(_handle);

        var result = await provider.RunUnderLockAsync("orders", _ =>
        {
            Assert.False(_handle.IsReleased);
            return Task.FromResult(42);
        });

        Assert.Equal((42, "orders", true), (result, provider.Name, _handle.IsReleased));
    }

    [Fact]
    public async Task A_failure_of_the_action_passes_through_also_when_the_release_fails()
    {
        _handle.ReleaseFailure = new IOException("connection closed");
        var failure = new InvalidOperationException("action failed");

        Assert.Same(failure, await Assert.ThrowsAsync<InvalidOperationException>(() => new Provider(_handle).RunUnderLockAsync<int>("orders", _ => throw failure)));
        Assert.True(_handle.IsReleased);
    }

    [Fact]
    public async Task A_lost_lock_stops_the_action_and_is_not_reported_as_a_cancellation()
    {
        await Assert.ThrowsAsync<TimeoutException>(() => new Provider(_handle).RunUnderLockAsync("orders", async token =>
        {
            _handle.Lose();
            await Task.Delay(Timeout.Infinite, token);
            return 0;
        }));
    }

    [Fact]
    public async Task A_failure_after_the_lock_was_lost_is_reported_as_the_lost_lock()
    {
        var failure = new InvalidOperationException("the driver's error for a cancelled command");

        var reported = await Assert.ThrowsAsync<TimeoutException>(() => new Provider(_handle).RunUnderLockAsync<int>("orders", _ =>
        {
            _handle.Lose();
            throw failure;
        }));

        Assert.Same(failure, reported.InnerException);
    }

    [Fact]
    public async Task Work_that_was_done_when_the_lock_was_lost_is_reported_as_done()
    {
        _handle.ReleaseFailure = new IOException("connection closed");

        Assert.Equal(42, await new Provider(_handle).RunUnderLockAsync("orders", _ =>
        {
            _handle.Lose();
            return Task.FromResult(42);
        }));
    }

    [Fact]
    public async Task A_cancellation_by_the_caller_stays_one()
    {
        using var caller = new CancellationTokenSource();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new Provider(_handle).RunUnderLockAsync("orders", async token =>
        {
            await caller.CancelAsync();
            await Task.Delay(Timeout.Infinite, token);
            return 0;
        }, caller.Token));
        Assert.True(_handle.IsReleased);
    }

    private sealed class Provider(Handle handle) : IDistributedLockProvider
    {
        public string? Name { get; private set; }

        public ValueTask<IDistributedSynchronizationHandle> AcquireLockAsync(string name, TimeSpan? timeout = null, CancellationToken cancellationToken = default)
        {
            Name = name;
            return ValueTask.FromResult<IDistributedSynchronizationHandle>(handle);
        }

        public IDistributedSynchronizationHandle? TryAcquireLock(string name, TimeSpan? timeout = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public ValueTask<IDistributedSynchronizationHandle?> TryAcquireLockAsync(string name, TimeSpan? timeout = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private sealed class Handle : IDistributedSynchronizationHandle
    {
        private readonly CancellationTokenSource _lost = new();
        public Exception? ReleaseFailure { get; set; }
        public bool IsReleased { get; private set; }
        public CancellationToken HandleLostToken => _lost.Token;
        public void Lose() => _lost.Cancel();
        public void Dispose() => throw new NotSupportedException();

        public ValueTask DisposeAsync()
        {
            IsReleased = true;
            return ReleaseFailure is null ? ValueTask.CompletedTask : ValueTask.FromException(ReleaseFailure);
        }
    }
}
