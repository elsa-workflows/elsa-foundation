using System.Diagnostics;
using Elsa.Workflows.Engine.Persistence.Sqlite;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Elsa.Workflows.Engine.Hosting.Tests;

/// <summary>Correlates a cold shell's stop deadline with the SQLite host warning (#6621).</summary>
internal sealed class SqliteScheduleStopLog(string site) : ILoggerProvider, ILogger
{
    private Task? _stopping;
    private long _start;

    public void BeginStop()
    {
        Write("begin");
        _start = Stopwatch.GetTimestamp();
    }

    public void ObserveTask(Task stopping) => Volatile.Write(ref _stopping, stopping);

    public CancellationTokenRegistration ObserveDeadline(CancellationToken token) =>
        token.UnsafeRegister(static (state, _) => ((SqliteScheduleStopLog)state!).CallerDeadline(), this);

    public void EndStop() => Write($"end elapsed-ms={Stopwatch.GetElapsedTime(_start).TotalMilliseconds:F0}");

    // The SQLite host emits this structured warning synchronously before entering its escalation grace.
    public void Log<TState>(LogLevel level, EventId eventId, TState state, Exception? error, Func<TState, Exception?, string> formatter)
    {
        if (level != LogLevel.Warning || state is not IReadOnlyList<KeyValuePair<string, object?>> fields ||
            !fields.Any(field => field.Key == "Deadline" && field.Value is "application shutdown"))
            return;

        Write($"deadline signal=host-warning node={Field("Node")} {StopStatus(Volatile.Read(ref _stopping))} " +
            $"phase={Field("StopPhase")} pass={Field("PassTask")} balance={Field("BalanceTask")} " +
            $"heartbeat={Field("HeartbeatTask")} beside={Field("BesideTask")}");

        string Field(string key) => fields.FirstOrDefault(field => field.Key == key).Value?.ToString() ?? "unavailable";
    }

    private void CallerDeadline()
    {
        var stopping = Volatile.Read(ref _stopping);
        if (stopping?.IsCompleted != true)
            Write($"deadline signal=caller-token {StopStatus(stopping)}");
    }

    private string StopStatus(Task? stopping) =>
        $"elapsed-ms={Stopwatch.GetElapsedTime(_start).TotalMilliseconds:F0} stop-task={stopping?.Status.ToString() ?? "not-returned"}";

    private void Write(string detail)
    {
        try
        {
            Console.Error.WriteLine($"sqlite-schedule-stop site={site} {detail}");
            Console.Error.Flush();
        }
        catch (IOException) { } // Evidence output must not change the shutdown result.
    }

    public ILogger CreateLogger(string categoryName) =>
        categoryName == typeof(SqliteEmbeddedHostedService).FullName ? this : NullLogger.Instance;
    public bool IsEnabled(LogLevel logLevel) => logLevel == LogLevel.Warning;
    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
    public void Dispose() { }
}
