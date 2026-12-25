using Elsa.Endurance.Cluster;
using Elsa.Endurance.Orders;
using Elsa.Workflows;

namespace Elsa.Endurance.Scenarios;

/// <summary>A timer starts a run every few seconds. Each time that it is due starts one run, whichever host is alive.</summary>
internal sealed class Heartbeat : Scenario
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan LongestSilence = TimeSpan.FromMinutes(2);

    private DateTimeOffset? _last;

    public override string Name => "heartbeat";
    public override bool StartsItself => true;

    public override Task PublishAsync(ElsaClient elsa, Uri effects) => elsa.PublishAsync(Name, new Workflow(effects, Name));

    public override Task DriveAsync(Order order, ElsaClient elsa, CancellationToken cancellationToken) => throw new NotSupportedException();

    public override IReadOnlyCollection<string> Steps(Order order) => ["beat"];

    public override IEnumerable<string> Check(Order order)
    {
        var now = order["beat"]!.FirstSeen;
        if (now - _last > LongestSilence) yield return $"The timer was silent from {_last:HH:mm:ss} to {now:HH:mm:ss}.";
        _last = now;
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
