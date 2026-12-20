extern alias ActivityContracts;

using System.Text.Json;
using ActivityContracts::Elsa.Activities;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Scheduling;

namespace Elsa.Activities.Scheduling.Activities;

internal sealed class SchedulingTriggerIndex(IRecurringScheduleCalculator calendar) : ITriggerIndex
{
    internal const string Namespace = "schedule-start";

    public string KeyPrefix => Namespace;

    public IReadOnlySet<string> ActivityTypes { get; } =
        new HashSet<string>(StringComparer.Ordinal) { Timer.ActivityType, Cron.ActivityType };

    public TriggerCheck Check(IReadOnlyList<ServedTrigger> candidates, IReadOnlyList<ServedTrigger> served)
    {
        var occupied = served.Where(trigger => trigger.Start is { Reach: TriggerReach.Recurrence })
            .Select(trigger => trigger.Start!.Key).ToHashSet(StringComparer.Ordinal);
        var starts = new Dictionary<string, TriggerStart>(StringComparer.Ordinal);
        var refusals = new List<ActivityFault>();
        foreach (var trigger in candidates)
        {
            if (!trigger.StartsRun)
            {
                refusals.Add(new("schedule.start.placement",
                    $"Recurring trigger '{trigger.ActivityId}' cannot start this workflow. A recurring trigger must be on the workflow's start path. Use Delay for a wait in the middle of a workflow."));
                continue;
            }

            var isInterval = trigger.Type == Timer.ActivityType;
            var input = isInterval ? nameof(Timer.Interval) : nameof(Cron.Expression);
            var literal = trigger.LiteralInputs.GetValueOrDefault(input);
            if (literal.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(literal.GetString()))
            {
                refusals.Add(new("schedule.start.literal",
                    $"Recurring trigger '{trigger.ActivityId}' requires a literal '{input}' when published."));
                continue;
            }

            Recurrence recurrence;
            try
            {
                var value = literal.GetString()!.Trim();
                if (isInterval)
                {
                    var interval = RecurringScheduleInterval.ParsePositive(value);
                    if (interval < TimeSpan.FromSeconds(1))
                        throw new FormatException("A recurring interval must be at least one second.");
                    recurrence = new Recurrence.Interval(interval);
                }
                else
                {
                    _ = calendar.ComputeNext(RecurringScheduleKind.Cron, value, DateTimeOffset.UnixEpoch);
                    recurrence = new Recurrence.Cron(value);
                }
            }
            catch (Exception invalid) when (invalid is ArgumentException or FormatException or OverflowException)
            {
                refusals.Add(new("schedule.start.recurrence",
                    $"Recurring trigger '{trigger.ActivityId}' has an invalid '{input}': {invalid.Message}"));
                continue;
            }

            var key = $"{Namespace}:{trigger.Definition}:{trigger.ActivityId}";
            if (!occupied.Add(key))
            {
                refusals.Add(new("schedule.start.conflict",
                    $"Definition '{trigger.Definition}' already schedules trigger '{trigger.ActivityId}' from another slot. A definition's schedule runs one version: publish the scheduled definition to one channel."));
                continue;
            }
            starts.Add(trigger.ActivityId, new(key, TriggerReach.Recurrence, recurrence));
        }
        return new(starts, refusals);
    }

    // The host applies the indexed schedule through its transactional publication control.
    public ValueTask ApplyAsync(IReadOnlyList<ServedTrigger> triggers, long generation, CancellationToken cancellationToken = default) =>
        ValueTask.CompletedTask;
}
