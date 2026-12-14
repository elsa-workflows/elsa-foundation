using System.Diagnostics;
using System.Reflection;
using Elsa.Workflows.Runtime.KernelHosting;
using Kernel.Runtime.Hosting;
using Microsoft.Extensions.Logging;

namespace Elsa.Workflows.Runtime.KernelHost.Tests;

/// <summary>Identifies the cold shell and samples its still-pending tasks if the stop deadline fires (#6621).</summary>
internal sealed class SqliteScheduleStopLog(string site) : ILoggerProvider, ILogger
{
    private KernelShellRuntime? _shell;
    private object? _hosted;
    private RuntimeNode? _node;
    private long _start;
    private int _reported;

    public void BeginStop(KernelShellRuntime shell)
    {
        _shell = shell;
        _hosted = Field(Field(shell, "_owner"), "_service");
        var startup = Field(_hosted, "_startup") as Task<RuntimeNode>;
        _node = startup?.IsCompletedSuccessfully == true ? startup.Result : null;
        Write("begin");
        _start = Stopwatch.GetTimestamp();
    }

    public CancellationTokenRegistration ObserveDeadline(CancellationToken token) =>
        token.UnsafeRegister(static (state, _) => ((SqliteScheduleStopLog)state!).Deadline("caller-token"), this);

    public void EndStop() => Write($"end elapsed-ms={Stopwatch.GetElapsedTime(_start).TotalMilliseconds:F0}");

    // The SQLite host emits this structured warning synchronously before entering its escalation grace.
    // This path can still report if the token's callbacks are delayed by shutdown work.
    public void Log<TState>(LogLevel level, EventId eventId, TState state, Exception? error, Func<TState, Exception?, string> formatter)
    {
        if (level != LogLevel.Warning || _node is null || state is not IReadOnlyList<KeyValuePair<string, object?>> fields)
            return;
        if (fields.Any(field => field.Key == "Deadline" && field.Value is "application shutdown") &&
            fields.Any(field => field.Key == "Node" && Equals(field.Value, _node.Node)))
            Deadline("host-warning");
    }

    private void Deadline(string signal)
    {
        if (Interlocked.Exchange(ref _reported, 1) != 0) return;
        Write($"deadline signal={signal} elapsed-ms={Stopwatch.GetElapsedTime(_start).TotalMilliseconds:F0} " +
              $"maintenance={Status(_shell, "_maintenance")} hosted-stop={Status(_hosted, "_shutdown")} " +
              $"halt={Status(_node, "_halted")} pass-loop={Status(_node, "_loop")} releases={Status(_node, "_releases")} " +
              $"heartbeat={Status(_node, "_heartbeats")} beside={Status(_node, "_besideRun")} " +
              $"partition-stop={Status(_node?.Runtime, "_stopping")} partition-join={Status(_node?.Runtime, "_stopJoined")}");
    }

    // These are direct task fields and the typed startup result. Avoid reading compiler-generated async state.
    private static object? Field(object? target, string name) =>
        target?.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(target);

    private static string Status(object? target, string name)
    {
        var field = target?.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
        if (field is null) return "unavailable";
        return field.GetValue(target) is Task task ? task.Status.ToString() : "not-started";
    }

    private void Write(string detail)
    {
        try
        {
            Console.Error.WriteLine($"sqlite-schedule-stop site={site} node={_node?.Node ?? "unavailable"} {detail}");
            Console.Error.Flush();
        }
        catch (IOException) { } // Evidence output must not change the shutdown result.
    }

    public ILogger CreateLogger(string categoryName) => this;
    public bool IsEnabled(LogLevel logLevel) => logLevel == LogLevel.Warning;
    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
    public void Dispose() { }
}
