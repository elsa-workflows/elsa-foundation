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
    private DateTimeOffset _heardAt;
    private DateTimeOffset _latestChecked;
    private int _count;

    public override string Name => "heartbeat";
    public override bool StartsItself => true;

    public override async Task PublishAsync(ElsaClient elsa, Uri effects, CancellationToken cancellationToken)
    {
        _publishedAt = _heardAt = DateTimeOffset.UtcNow;
        await elsa.PublishAsync(Name, new Workflow(effects, Name), cancellationToken);
    }

    public override Task DriveAsync(Order order, ElsaClient elsa, CancellationToken cancellationToken) => throw new NotSupportedException();

    public override IReadOnlyCollection<string> Steps(Order order) => ["beat"];

    public override string? CheckProgress(IReadOnlyCollection<Order> open, DateTimeOffset now)
    {
        _heardAt = open.Select(order => order.OpenedAt).Append(_heardAt).Max();
        return now - _heardAt > LongestSilence ? $"The timer is silent since {_heardAt:HH:mm:ss}." : null;
    }

    public override IEnumerable<string> Check(Order order)
    {
        _count++;
        if (order.OpenedAt > _latestChecked) _latestChecked = order.OpenedAt;
        var due = (int)((_latestChecked - _publishedAt) / Interval);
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
