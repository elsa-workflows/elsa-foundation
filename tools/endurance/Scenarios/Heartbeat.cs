using Elsa.Endurance.Cluster;
using Elsa.Endurance.Orders;
using Elsa.Workflows;

namespace Elsa.Endurance.Scenarios;

/// <summary>A timer starts a run every few seconds. Each time that it is due starts one run, whichever host is alive.</summary>
internal sealed class Heartbeat : Scenario
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan LongestSilence = TimeSpan.FromMinutes(2);

    private DateTimeOffset _publishedAt;
    private DateTimeOffset _latest;
    private int _count;

    public override string Name => "heartbeat";
    public override bool StartsItself => true;

    public override async Task PublishAsync(ElsaClient elsa, Uri effects)
    {
        _publishedAt = DateTimeOffset.UtcNow;
        await elsa.PublishAsync(Name, new Workflow(effects, Name));
    }

    public override Task DriveAsync(Order order, ElsaClient elsa, CancellationToken cancellationToken) => throw new NotSupportedException();

    public override IReadOnlyCollection<string> Steps(Order order) => ["beat"];

    // An order stays open for longer than the longest silence, so one of the open orders shows that the timer is alive.
    public override string? CheckProgress(IReadOnlyCollection<Order> open, DateTimeOffset now) =>
        now - _publishedAt > LongestSilence && open.All(order => now - order.OpenedAt > LongestSilence) ? $"The timer was silent for {LongestSilence} at {now:HH:mm:ss}." : null;

    public override IEnumerable<string> Check(Order order)
    {
        _count++;
        if (order.OpenedAt > _latest) _latest = order.OpenedAt;
        var due = (int)((_latest - _publishedAt) / Interval) + 1;
        if (_count > due) yield return $"The timer started {_count} runs, but was due only {due} times.";
    }

    private sealed class Workflow(Uri effects, string name) : WorkflowDefinition<NoRequest>
    {
        protected override void Build(IWorkflowBuilder<NoRequest> workflow)
        {
            workflow.Timer(interval: Interval.ToString());
            new EffectSteps<NoRequest>(workflow, effects, workflow.Value(name)).Send(workflow, "beat");
        }
    }
}
