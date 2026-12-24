using System.Text.Json.Nodes;
using Models = Kernel.Model.Contracts;

namespace Kernel.Native;

/// <summary>
/// A recurring start trigger of a registered definition with an interval or a calendar expression. It is keyed by the
/// definition and node, not by the workflow (the artifact), so a republished definition keeps its schedule actor and points
/// its run at the new workflow.
/// </summary>
public sealed record NativeSchedule(string Workflow, string Node, string Kind, string Value)
{
    public const string Interval = "interval";
    public const string Cron = "cron";

    /// <summary>The definition the workflow is a version of (<see cref="Native.Workflow.Definition"/>); the workflow itself unless set.</summary>
    public string Definition { get => _definition ?? Workflow; init => _definition = value; }
    private readonly string? _definition;

    /// <summary>The caller key of the schedule's actor: one per definition and trigger.</summary>
    public string Key => $"schedule:{Definition}:{Node}";

    /// <summary>The start key each occurrence publishes to; the host registers <see cref="Start"/> on it.</summary>
    public string StartKey => IndexedStartKey ?? $"schedule-start:{Definition}:{Node}";
    internal string? IndexedStartKey { get; init; }

    /// <summary>The run each occurrence starts: the workflow, begun at its trigger, under its definition.</summary>
    public Models.WorkflowStart Start(string mode = Modes.Balanced) =>
        NativeExecutionModel.Start(Workflow, mode, triggerNode: Node, trigger: JsonValue.Create(Key), definition: Definition);
}

/// <summary>A recurring start trigger the model does not accept.</summary>
public sealed class NativeScheduleException(string message) : ArgumentException(message);

/// <summary>The indexed recurrences of the currently serving publications.</summary>
public sealed class NativeSchedules
{
    internal NativeSchedules(IEnumerable<NativeSchedule> schedules)
    {
        All = schedules.ToArray();
        if (All.GroupBy(schedule => schedule.Key, StringComparer.Ordinal).FirstOrDefault(group => group.Count() > 1) is { } conflict)
            throw new NativeScheduleException($"Definition '{conflict.First().Definition}' has more than one schedule for '{conflict.First().Node}'. A definition's schedule runs one version: publish the scheduled definition to one channel.");
    }

    public IReadOnlyList<NativeSchedule> All { get; }
}
