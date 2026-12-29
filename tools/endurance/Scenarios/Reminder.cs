using Elsa.Endurance.Cluster;
using Elsa.Endurance.Orders;
using Elsa.Workflows;

namespace Elsa.Endurance.Scenarios;

/// <summary>A run sleeps on a timer that has to survive every host.</summary>
internal sealed class Reminder : Scenario
{
    private PublishedWorkflow _workflow = null!;

    public override string Name => "reminder";
    public override double Share => 2;
    public override TimeSpan PlannedWait => TimeSpan.FromSeconds(30);

    public override async Task PublishAsync(ElsaClient elsa, Uri effects, CancellationToken cancellationToken) => _workflow = await elsa.PublishAsync(Name, new Workflow(effects, PlannedWait), cancellationToken);

    public override async Task DriveAsync(Order order, ElsaClient elsa, CancellationToken cancellationToken) =>
        (order.Start, _) = await elsa.StartAsync(_workflow, new OrderRequest(order.Id), order.Id, cancellationToken);

    public override IReadOnlyCollection<string> Steps(Order order) => ["ordered", "reminded"];

    public override IEnumerable<string> Check(Order order)
    {
        var waited = order["reminded"]!.FirstSeen - order["ordered"]!.FirstSeen;
        if (waited < PlannedWait) yield return $"The reminder came after {waited}, before the delay of {PlannedWait} was over.";
    }

    private sealed class Workflow(Uri effects, TimeSpan delay) : WorkflowDefinition<OrderRequest>
    {
        protected override void Build(IWorkflowBuilder<OrderRequest> workflow)
        {
            var steps = new EffectSteps<OrderRequest>(workflow, effects, workflow.From(request => request.Order));
            steps.Send(workflow, "ordered");
            workflow.Delay(duration: delay);
            steps.Send(workflow, "reminded");
        }
    }
}
