using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Elsa.Foundation.Hosting.Tests;

/// <summary>Runs alone, because the thread pool belongs to the whole process.</summary>
[CollectionDefinition(nameof(BlockedThreadPoolGuardTests), DisableParallelization = true)]
[Collection(nameof(BlockedThreadPoolGuardTests))]
public sealed class BlockedThreadPoolGuardTests
{
    [Fact]
    public void Work_goes_on_while_threads_are_blocked_and_the_minimum_returns_afterwards()
    {
        ThreadPool.GetMinThreads(out var usual, out _);
        using var release = new ManualResetEventSlim();
        using var reached = new ManualResetEventSlim();
        using var guard = new BlockedThreadPoolGuard(NullLogger<BlockedThreadPoolGuard>.Instance) { KeepFor = TimeSpan.FromSeconds(1) };
        guard.StartAsync(CancellationToken.None);
        try
        {
            // By itself the pool adds about two threads per second, so it would reach the last item after half a minute.
            for (var count = ThreadPool.ThreadCount + 64; count > 0; count--) ThreadPool.UnsafeQueueUserWorkItem(_ => release.Wait(), null);
            ThreadPool.UnsafeQueueUserWorkItem(_ => reached.Set(), null);
            Assert.True(reached.Wait(TimeSpan.FromSeconds(10)));
        }
        finally { release.Set(); }

        Assert.True(SpinWait.SpinUntil(() => MinimumIs(usual), TimeSpan.FromSeconds(10)));
    }

    private static bool MinimumIs(int threads)
    {
        ThreadPool.GetMinThreads(out var minimum, out _);
        return minimum == threads;
    }
}
