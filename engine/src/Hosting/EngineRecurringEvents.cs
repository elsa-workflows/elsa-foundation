using System.Text.Json;
using Elsa.Activities;
using Elsa.Workflows.Engine.Contracts;
using Elsa.Workflows.Engine.Model.WorkflowActors;

namespace Elsa.Workflows.Engine.Hosting;

internal sealed class EngineRecurringEvents(EngineShellRuntime runtime, ActivityKeyRegistry keys) : IRecurringEvents
{
    public ValueTask SetAsync(string key, Recurrence recurrence, long revision, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(recurrence);
        var schedule = recurrence switch
        {
            Recurrence.Interval interval when interval.Duration >= RecurringSchedule.MinInterval =>
                new RecurringSchedule(RecurringSchedule.Interval, System.Xml.XmlConvert.ToString(interval.Duration)),
            Recurrence.Cron cron when !string.IsNullOrWhiteSpace(cron.Expression) && CronosCalendar.Error(cron.Expression.Trim()) is null =>
                new RecurringSchedule(RecurringSchedule.Cron, cron.Expression.Trim()),
            Recurrence.Interval => throw new ArgumentException("The recurring interval must be at least one second.", nameof(recurrence)),
            _ => throw new ArgumentException("The recurring event requires a valid cron expression.", nameof(recurrence))
        };
        return ApplyAsync(key, revision, ScheduleControlKind.Set,
            JsonSerializer.Serialize(new ScheduleHeader(schedule, key, revision)), cancellationToken);
    }

    public ValueTask RemoveAsync(string key, long revision, CancellationToken cancellationToken = default) =>
        ApplyAsync(key, revision, ScheduleControlKind.Stop, null, cancellationToken);

    private async ValueTask ApplyAsync(string key, long revision, ScheduleControlKind kind, string? header, CancellationToken token)
    {
        if (keys.Find(key) is null || key.Contains('\0'))
            throw new ArgumentException($"The event key must use a registered namespace, fit within {ActivityKeyRegistry.MaxKeyBytes} UTF-8 bytes and not end with a space.", nameof(key));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(revision);
        var result = await runtime.ApplyRecurringEventControlAsync(key, revision, kind, header, token);
        if (result.Outcome == ScheduleControlOutcome.Conflict)
            throw new InvalidOperationException("The recurring event revision already identifies a different control.");
    }
}
