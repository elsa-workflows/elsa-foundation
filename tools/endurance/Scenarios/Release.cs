using Elsa.Endurance.Cluster;
using Elsa.Endurance.Orders;
using Elsa.Workflows;

namespace Elsa.Endurance.Scenarios;

/// <summary>
/// Somebody publishes a workflow while the cluster works, starts it at once, and deletes it before the run has ended. Every host
/// has to know the new workflow from the moment that it is published, and the starts of all other workflows go on.
/// </summary>
internal sealed class Release : Scenario
{
    private Uri _effects = null!;

    public override string Name => "release";
    public override double Share => 0.2;

    public override Task PublishAsync(ElsaClient elsa, Uri effects, CancellationToken cancellationToken)
    {
        _effects = effects;
        return Task.CompletedTask;
    }

    public override async Task DriveAsync(Order order, ElsaClient elsa, CancellationToken cancellationToken)
    {
        var workflow = await elsa.PublishAsync(order.Id, new Workflow(_effects), cancellationToken);
        (order.Start, _) = await elsa.StartAsync(workflow, new OrderRequest(order.Id), order.Id, cancellationToken);
        await elsa.DeleteAsync(workflow, cancellationToken);
    }

    public override IReadOnlyCollection<string> Steps(Order order) => ["first", "second"];

    private sealed class Workflow(Uri effects) : WorkflowDefinition<OrderRequest>
    {
        protected override void Build(IWorkflowBuilder<OrderRequest> workflow)
        {
            var steps = new EffectSteps<OrderRequest>(workflow, effects, workflow.From(request => request.Order));
            steps.Send(workflow, "first");
            steps.Send(workflow, "second");
        }
    }
}
