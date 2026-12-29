using Elsa.Endurance.Cluster;
using Elsa.Endurance.Orders;
using Elsa.Primitives.Models;
using Elsa.Workflows;

namespace Elsa.Endurance.Scenarios;

/// <summary>Only one run may be active in the whole cluster, however many hosts get a start at the same time.</summary>
internal sealed class Singleton : Scenario
{
    private readonly List<(string Order, DateTimeOffset Entered, DateTimeOffset Left)> _visits = [];
    private PublishedWorkflow _workflow = null!;

    public override string Name => "singleton";
    public override bool MayBeRefused => true;
    public override TimeSpan PlannedWait => TimeSpan.FromSeconds(3);

    public override async Task PublishAsync(ElsaClient elsa, Uri effects, CancellationToken cancellationToken) => _workflow = await elsa.PublishAsync(Name, new Workflow(effects, PlannedWait), cancellationToken);

    public override async Task DriveAsync(Order order, ElsaClient elsa, CancellationToken cancellationToken) =>
        (order.Start, _) = await elsa.StartAsync(_workflow, new OrderRequest(order.Id), order.Id, cancellationToken);

    public override IReadOnlyCollection<string> Steps(Order order) => ["enter", "leave"];

    public override IEnumerable<string> Check(Order order)
    {
        var (entered, left) = (order["enter"]!.FirstSeen, order["leave"]!.FirstSeen);
        foreach (var other in _visits.Where(other => entered < other.Left && other.Entered < left))
            yield return $"The run was active from {entered:O} to {left:O}, at the same time as {other.Order} ({other.Entered:O} to {other.Left:O}).";

        // Orders are checked soon after they are complete, so only recent visits can overlap.
        _visits.RemoveAll(other => other.Left < entered - TimeSpan.FromHours(1));
        _visits.Add((order.Id, entered, left));
    }

    private sealed class Workflow(Uri effects, TimeSpan stay) : WorkflowDefinition<OrderRequest>
    {
        protected override void Build(IWorkflowBuilder<OrderRequest> workflow)
        {
            workflow.ActivationStrategy = ActivationStrategyBuiltIns.Singleton;
            var steps = new EffectSteps<OrderRequest>(workflow, effects, workflow.From(request => request.Order));
            steps.Send(workflow, "enter");
            workflow.Delay(duration: stay);
            steps.Send(workflow, "leave");
        }
    }
}
