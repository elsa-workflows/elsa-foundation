using System.Text.Json.Nodes;

namespace Kernel.Native;

/// <summary>Schedule selection for the standalone simulator's Native fixtures.</summary>
public sealed class PrototypeSchedules
{
    private readonly List<NativeSchedule> _schedules = [];

    /// <param name="registry">
    /// The workflows that serve: one version per scheduled definition (release 1 serves one slot of each), not every
    /// workflow instances still run, or a republished definition's two versions would both claim its schedule.
    /// </param>
    /// <param name="cronError">The host's check of a cron expression: null when it reads, else why not. Without one, every expression is refused.</param>
    public PrototypeSchedules(WorkflowRegistry registry, Func<string, string?>? cronError = null) : this(registry.All, cronError) { }

    /// <summary>Builds the schedule table from logical publications, which may share one stored workflow artifact.</summary>
    public static PrototypeSchedules ForPublications(IEnumerable<Workflow> workflows, Func<string, string?>? cronError = null) =>
        new(workflows, cronError);

    private PrototypeSchedules(IEnumerable<Workflow> workflows, Func<string, string?>? cronError)
    {
        foreach (var workflow in workflows.OrderBy(w => w.Id, StringComparer.Ordinal))
        {
            var starts = NativeStartTriggers.RecurrenceStartsOf(workflow.Root).ToHashSet();
            foreach (var node in workflow.Nodes.Values.Where(n => n.Type == typeof(Timer) || n.Type == typeof(Cron)).OrderBy(n => n.Id, StringComparer.Ordinal))
            {
                if (!starts.Contains(node))
                    throw new NativeScheduleException($"Definition '{workflow.Definition}', {node.Type.Name} '{node.Id}': a recurring start trigger must be where a run begins; use a Delay to wait in the middle of a workflow.");
                if (node.Type == typeof(Timer))
                {
                    var interval = Literal(workflow, node, "Interval");
                    if (!ScheduleIntervals.TryParse(interval, out _))
                        throw new NativeScheduleException($"Definition '{workflow.Definition}', Timer '{node.Id}': '{interval}' is no ISO 8601 duration or time span of at least {ScheduleIntervals.MinInterval.TotalSeconds:0} second.");
                    _schedules.Add(new(workflow.Id, node.Id, NativeSchedule.Interval, interval.Trim()) { Definition = workflow.Definition });
                }
                else if (node.Type == typeof(Cron))
                {
                    var expression = Literal(workflow, node, "Expression");
                    if ((cronError is null ? "the host reads no cron expressions" : cronError(expression)) is { } error)
                        throw new NativeScheduleException($"Definition '{workflow.Definition}', Cron '{node.Id}': '{expression}' is refused: {error}.");
                    _schedules.Add(new(workflow.Id, node.Id, NativeSchedule.Cron, expression.Trim()) { Definition = workflow.Definition });
                }
            }
        }
        Claim();
    }

    public IReadOnlyList<NativeSchedule> All => _schedules;

    private void Claim()
    {
        // Schedules are built over the workflows that serve, one per definition: two versions of one definition would
        // fire one schedule twice.
        foreach (var clash in _schedules.GroupBy(s => s.Key, StringComparer.Ordinal).Where(g => g.Count() > 1))
            throw new NativeScheduleException($"Definition '{clash.First().Definition}' would schedule '{clash.First().Node}' from {clash.Count()} versions at once. A definition's schedule runs one version: publish the scheduled definition to one channel.");
    }

    private static string Literal(Workflow workflow, Node node, string input) =>
        node.Inputs.GetValueOrDefault(input) is LiteralBinding { Value: JsonValue value } && value.TryGetValue<string>(out var text)
            ? text
            : throw new NativeScheduleException($"Definition '{workflow.Definition}', {node.Type.Name} '{node.Id}': its {input} must be a literal, fixed when the definition is registered.");
}
