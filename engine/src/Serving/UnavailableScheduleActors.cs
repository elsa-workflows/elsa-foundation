using Elsa.Workflows.Engine.Model.WorkflowActors;

namespace Elsa.Workflows.Engine.Serving;

/// <summary>
/// The schedule actors of a host that runs none. Such a host also says <c>Schedules: false</c> in its
/// <see cref="KernelHostCapabilities"/>, so a Timer or Cron publish is refused where it is mapped and nothing reaches here;
/// should one still, setting a schedule throws with <paramref name="reason"/>. Stopping a schedule does nothing, since
/// none runs, so unpublishing never fails on it.
/// </summary>
public sealed class UnavailableScheduleActors(string reason) : IScheduleActors
{
    public string Reason { get; } = string.IsNullOrWhiteSpace(reason) ? throw new ArgumentException("Name why schedules are unavailable.", nameof(reason)) : reason;

    public ValueTask SetAsync(string key, long revision, RecurringSchedule schedule, string startKey, CancellationToken cancellationToken = default) => Refuse();

    public ValueTask StopAsync(string key, long revision, CancellationToken cancellationToken = default) => ValueTask.CompletedTask;

    private ValueTask Refuse() => ValueTask.FromException(new InvalidOperationException(Reason));
}
