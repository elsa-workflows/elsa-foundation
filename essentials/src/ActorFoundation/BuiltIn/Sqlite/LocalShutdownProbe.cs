using System.Collections.Concurrent;
using System.Data.Common;
using System.Diagnostics;
using Kernel.Durable;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Kernel.Foundation.Sqlite;

// Disposable source overlay for #6621. It records no SQL, parameters, paths, or actor data.
internal sealed class LocalShutdownProbe : DbCommandInterceptor
{
    internal static readonly LocalShutdownProbe Instance = new();
    private static readonly string? Directory = Environment.GetEnvironmentVariable("ELSA_LOCAL_SHUTDOWN_WITNESS");
    private static readonly ConcurrentDictionary<Guid, (string Category, long Since)> Entered = new();
    private static int _injected;

    internal static string Read() => string.Join(',', Entered.Values.Select(item =>
        $"{item.Category}/{Stopwatch.GetElapsedTime(item.Since).TotalMilliseconds:F0}ms"));

    private static void Begin(CommandEventData data)
    {
        if (Directory is null) return;
        Entered.TryAdd(data.CommandId, ($"{data.ExecuteMethod}/{data.CommandSource}", Stopwatch.GetTimestamp()));
        if ((DurableHost.TurnContext.Value is "scope-pass" or "node-pass") &&
            File.Exists(Path.Combine(Directory, "arm-store-entry")) && Interlocked.CompareExchange(ref _injected, 1, 0) == 0)
        {
            Entered[data.CommandId] = ($"injected-before-provider/{data.ExecuteMethod}/{data.CommandSource}", Stopwatch.GetTimestamp());
            File.WriteAllText(Path.Combine(Directory, "store-entry"), "injected before SQLite provider call");
            Thread.Sleep(TimeSpan.FromSeconds(8));
        }
    }

    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData,
        InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
    {
        Begin(eventData);
        return ValueTask.FromResult(result);
    }

    public override ValueTask<DbDataReader> ReaderExecutedAsync(DbCommand command, CommandExecutedEventData eventData,
        DbDataReader result, CancellationToken cancellationToken = default)
    {
        Entered.TryRemove(eventData.CommandId, out _);
        return ValueTask.FromResult(result);
    }

    public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData,
        InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        Begin(eventData);
        return ValueTask.FromResult(result);
    }

    public override ValueTask<int> NonQueryExecutedAsync(DbCommand command, CommandExecutedEventData eventData,
        int result, CancellationToken cancellationToken = default)
    {
        Entered.TryRemove(eventData.CommandId, out _);
        return ValueTask.FromResult(result);
    }

    public override Task CommandFailedAsync(DbCommand command, CommandErrorEventData eventData, CancellationToken cancellationToken = default)
    {
        Entered.TryRemove(eventData.CommandId, out _);
        return Task.CompletedTask;
    }

    public override Task CommandCanceledAsync(DbCommand command, CommandEndEventData eventData, CancellationToken cancellationToken = default)
    {
        Entered.TryRemove(eventData.CommandId, out _);
        return Task.CompletedTask;
    }
}
