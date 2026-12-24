using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;

namespace Kernel.Foundation.Contracts;

// Disposable #6621 instrumentation retained outside all delivery branches.
public sealed class LocalStopObservation : IDisposable
{
    private static readonly string? Directory = Environment.GetEnvironmentVariable("ELSA_LOCAL_SHUTDOWN_WITNESS");
    private static readonly ConcurrentDictionary<long, LocalStopObservation> Active = new();
    private static readonly ConcurrentDictionary<string, string> Completed = new();
    private static long _next;
    private static int _selected;
    private static readonly object OutputLock = new();
    private static readonly AsyncLocal<ScheduleJob?> CurrentJob = new();
    private static readonly bool TraceEnabled = Directory is not null && File.Exists(Path.Combine(Directory, "trace-exact-lease"));

    private sealed record ScheduleJob(string Reference, long Arm, string Timer, long Due, long OfferDeadline,
        string Attempt, int AttemptNumber, long? AttemptDeadline);

    public static async ValueTask<T> TraceJobAsync<T>(string reference, long arm, string timer, long due, long offerDeadline,
        IJob job, CancellationToken token, Func<ValueTask<T>> invoke)
    {
        if (!TraceEnabled) return await invoke();
        var prior = CurrentJob.Value;
        var current = new ScheduleJob(reference, arm, timer, due, offerDeadline, job.AttemptId, job.AttemptNumber, job.Deadline);
        CurrentJob.Value = current;
        using var cancellation = token.UnsafeRegister(_ => Append("job-token-cancelled", null, 0, true, current), null);
        try
        {
            Append("job-entered", null, 0, token.IsCancellationRequested, current);
            var operation = invoke();
            Append(operation.IsCompleted ? "job-returned-ready" : "job-returned-pending", null, 0, token.IsCancellationRequested, current);
            var result = await operation;
            Append("job-returned", null, 0, token.IsCancellationRequested, current);
            return result;
        }
        catch (OperationCanceledException)
        {
            Append("job-threw-cancellation", null, 0, token.IsCancellationRequested, current);
            throw;
        }
        finally { CurrentJob.Value = prior; }
    }

    private static void Trace(string stage, string lease, long ticks, bool cancelled)
    {
        if (!TraceEnabled || (CurrentJob.Value is null && !lease.StartsWith("kernel-schedule:", StringComparison.Ordinal))) return;
        var job = CurrentJob.Value;
        Append(stage, lease, ticks, cancelled, job);
        if (job is null || stage != "lease-operation" || !File.Exists(Path.Combine(Directory!, "arm-runtime-writer")) ||
            Interlocked.CompareExchange(ref _selected, 1, 0) != 0) return;
        var temporary = Path.Combine(Directory!, "selection.private.tmp");
        File.WriteAllText(temporary, JsonSerializer.Serialize(new { lease, Occurrence = lease.Split(':')[1], job }));
        File.Move(temporary, Path.Combine(Directory!, "selection.private.json"));
    }

    private static void Append(string stage, string? lease, long ticks, bool cancelled, ScheduleJob? job)
    {
        lock (OutputLock)
            File.AppendAllText(Path.Combine(Directory!, "lease-trace.private.jsonl"), JsonSerializer.Serialize(new
            {
                stage, lease, ticks, cancelled, job, pid = Environment.ProcessId, utcMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                defaultScheduler = TaskScheduler.Current == TaskScheduler.Default
            }) + "\n");
    }

    static LocalStopObservation()
    {
        if (Directory is null) return;
        AppContext.SetData("ga-stop-enter", (Func<string, (Action<bool>, IDisposable)?>)(category =>
            Enter(category) is { } observation ? (observation.Returned, observation) : null));
        AppContext.SetData("ga-stop-read", (Func<string>)Read);
        if (TraceEnabled) AppContext.SetData("ga-lease-trace", (Action<string, string, long, bool>)Trace);
    }
    private readonly long _id, _start;
    private readonly string _category, _scheduler;
    private volatile string _state = "calling";

    private LocalStopObservation(string category)
    {
        _category = category;
        _id = Interlocked.Increment(ref _next);
        _start = Stopwatch.GetTimestamp();
        _scheduler = ReferenceEquals(TaskScheduler.Current, AppContext.GetData("ga-stop-owner-scheduler")) ? "owner-exclusive" :
            TaskScheduler.Current == TaskScheduler.Default ? "default" : "nondefault";
        Active.TryAdd(_id, this);
        if (category == "runtime-job" && File.Exists(Path.Combine(Directory!, "arm-runtime-writer")))
            File.WriteAllText(Path.Combine(Directory!, "runtime-job-entered"), _scheduler);
    }

    public static LocalStopObservation? Enter(string category) => Directory is null ? null : new(category);
    public void Returned(bool ready) => _state = ready ? "returned-ready" : "returned-pending";
    public void Dispose()
    {
        if (Active.TryRemove(_id, out _)) Completed[_category] = Summary();
    }
    private string Summary() => $"{_category}/{_state}/{_scheduler}/{Stopwatch.GetElapsedTime(_start).TotalMilliseconds:F0}ms";
    public static string Read() => "active=" + string.Join(',', Active.Values.Select(item => item.Summary())) +
        " last=" + string.Join(',', Completed.Values.Order(StringComparer.Ordinal));
}
