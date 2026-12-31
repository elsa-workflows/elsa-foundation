using System.Text.Json.Serialization;
using Contract = Elsa.Actors.Core;

namespace Elsa.Workflows.Engine.Model;

/// <summary>A run that starts no more background jobs until the job queue has room. Its next look at the queue is a saved message.</summary>
/// <param name="Message">The message that wakes the run, or null when the run received it.</param>
/// <param name="Due">When the message arrives.</param>
/// <param name="Tries">How often the run found the queue full. Each time it waits longer.</param>
internal sealed record JobQueueWait(string? Message, long Due, int Tries);

internal sealed partial class NativeState
{
    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    internal JobQueueWait? JobQueueWait { get; set; }
}

internal sealed partial class Burst
{
    private static readonly TimeSpan LongestJobQueueWait = TimeSpan.FromSeconds(30);
    private readonly Dictionary<string, bool> _queueIsFull = new(StringComparer.Ordinal);

    // One answer per pool for the whole turn. A resume never starts a job, and other branches go on. This wait would end the burst, and
    // the activity would then read the default of a memory-only value. A workflow that has one starts its jobs at once.
    private bool WaitsForJobQueue(Work work) => !work.Resume && options.SelfSends && _wf.Nodes[work.Node!].Background &&
        !_wf.Storages.Contains(NativeValueStorage.Memory) &&
        QueueIsFull(JobPool(_wf.Nodes[work.Node!]));

    private string? JobPool(Node node) => JobPool(node.Hosted?.Activity);

    private string? JobPool(string? job) => (job is null ? null : options.JobPool?.Invoke(job)) ?? turn.JobPool;

    private bool QueueIsFull(string? pool)
    {
        if (options.JobQueueIsFull is not { } isFull) return false;
        if (_queueIsFull.TryGetValue(pool ?? "", out var full)) return full;
        return _queueIsFull[pool ?? ""] = isFull(pool);
    }

    private void ReceiveContinue(Contract.Message message)
    {
        if (_s.JobQueueWait is { } wait && wait.Message == message.Id) _s.JobQueueWait = wait with { Message = null };
    }

    private void ScheduleJobQueueWait()
    {
        if (!_s.Agenda.Exists(work => !work.Gone && Runnable(work) && WaitsForJobQueue(work)))
        {
            EndJobQueueWait();
            return;
        }
        if (_s.JobQueueWait is { Message: not null }) return;
        var tries = _s.JobQueueWait?.Tries ?? 0;
        var seconds = Math.Min(LongestJobQueueWait.TotalSeconds, Math.Pow(2, tries));
        var due = turn.Now + (long)(seconds * 1000);
        _s.JobQueueWait = new(turn.SendToSelf(NativeKinds.Continue, dueAt: due), due, tries + 1);
    }

    private void EndJobQueueWait()
    {
        if (_s.JobQueueWait is { Message: { } message }) turn.Recall(message);
        _s.JobQueueWait = null;
    }
}
