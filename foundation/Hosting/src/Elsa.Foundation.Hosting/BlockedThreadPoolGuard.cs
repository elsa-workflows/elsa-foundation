using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Elsa.Foundation.Hosting;

/// <summary>Gives the thread pool more threads while all of its threads are blocked, and only then.</summary>
/// <remarks>
/// <para>
/// Npgsql blocks a pool thread for up to 30 seconds for each command that times out while PostgreSQL is silent
/// (<c>NpgsqlConnector.DoCancelRequest</c>). The pool replaces blocked threads one at a time, about two per second, so the whole
/// host would stand still for as long: its health checks, its timers and its shutdown.
/// </para>
/// <para>
/// A high fixed minimum of threads prevents that too, but lets more threads than cores compete on a busy host. In the engine's
/// load test that cost 9% of the finished runs.
/// </para>
/// </remarks>
internal sealed class BlockedThreadPoolGuard(ILogger<BlockedThreadPoolGuard> logger) : IHostedService, IDisposable
{
    private const int MostThreads = 256;
    private static readonly TimeSpan CheckEvery = TimeSpan.FromMilliseconds(250);

    // The pool belongs to the process, which can run several hosts. Together they remember its own minimum, while it is raised.
    private static readonly Lock Pool = new();
    private static int? _usualMinimum;

    private readonly ManualResetEventSlim _disposed = new();

    /// <summary>How long the pool keeps its higher minimum after the last time that all threads were blocked.</summary>
    internal TimeSpan KeepFor { get; init; } = TimeSpan.FromMinutes(1);

    public Task StartAsync(CancellationToken cancellationToken)
    {
        // A timer or a task would wait for the pool that this watches.
        new Thread(Watch) { IsBackground = true, Name = nameof(BlockedThreadPoolGuard) }.Start();
        return Task.CompletedTask;
    }

    // The services that stop after this one still need the pool.
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public void Dispose() => _disposed.Set();

    private void Watch()
    {
        var keepUntil = 0L;
        var checksWithoutProgress = 0;
        var completed = ThreadPool.CompletedWorkItemCount;
        var worked = Environment.CpuUsage.TotalTime;
        var threads = ThreadPool.ThreadCount;
        while (!_disposed.Wait(CheckEvery))
        {
            var (completedBefore, workedBefore, threadsBefore) = (completed, worked, threads);
            (completed, worked, threads) = (ThreadPool.CompletedWorkItemCount, Environment.CpuUsage.TotalTime, ThreadPool.ThreadCount);

            // Threads that compute don't complete anything either for a while, but more threads would only slow them down.
            var isBlocked = completed == completedBefore && ThreadPool.PendingWorkItemCount > 0 && worked - workedBefore < CheckEvery / 2;
            if (isBlocked) checksWithoutProgress++;
            // A thread that the pool adds first completes the timers that are due, and only then blocks like the others. So work
            // that completes while threads are added doesn't show that the pool goes on.
            else if (threads <= threadsBefore) checksWithoutProgress = 0;

            // Once can be chance: an idle pool that gets its first work item during the check.
            if (isBlocked && checksWithoutProgress > 1)
            {
                keepUntil = Environment.TickCount64 + (long)KeepFor.TotalMilliseconds;
                AddThreads();
            }
            else if (keepUntil != 0 && Environment.TickCount64 >= keepUntil)
            {
                keepUntil = 0;
                Restore();
            }
        }
        if (keepUntil != 0) Restore();
    }

    private void AddThreads()
    {
        lock (Pool)
        {
            var threads = ThreadPool.ThreadCount;
            ThreadPool.GetMinThreads(out var minimum, out var ports);
            if (_usualMinimum is null)
            {
                _usualMinimum = minimum;
                logger.LogWarning("All {Threads} threads of the thread pool are blocked, so the host adds threads until work goes on. " +
                    "A database that doesn't answer is the usual cause.", threads);
            }
            ThreadPool.SetMinThreads(Math.Max(minimum, Math.Min(threads * 2, MostThreads)), ports);
        }
    }

    private static void Restore()
    {
        lock (Pool)
        {
            if (_usualMinimum is not { } minimum) return;
            ThreadPool.GetMinThreads(out _, out var ports);
            ThreadPool.SetMinThreads(minimum, ports);
            _usualMinimum = null;
        }
    }
}
