using Elsa.Endurance.Cluster;
using Elsa.Endurance.Orders;
using Elsa.Workflows;

namespace Elsa.Endurance.Scenarios;

/// <summary>The caller cancels a run that waits. Once Elsa confirms that, the rest of the run may never happen.</summary>
internal sealed class Cancellation : Scenario
{
    private PublishedWorkflow _workflow = null!;

    public override string Name => "cancellation";
    public override TimeSpan PlannedWait => TimeSpan.FromSeconds(30);

    public override async Task PublishAsync(ElsaClient elsa, Uri effects) => _workflow = await elsa.PublishAsync(Name, new Workflow(effects, PlannedWait));

    public override async Task DriveAsync(Order order, ElsaClient elsa, CancellationToken cancellationToken)
    {
        (order.Start, var run) = await elsa.StartAsync(_workflow, new OrderRequest(order.Id), order.Id, cancellationToken);
        while (order["begun"] is null) await Task.Delay(100, cancellationToken);
        if (await elsa.CancelAsync(run!, cancellationToken)) order.CancelledAt = DateTimeOffset.UtcNow;
    }

    // A fault can hold up the cancellation until the delay is over. Then the last step may have begun already.
    public override IReadOnlyCollection<string> Steps(Order order) =>
        order.CancelledAt is null || order["continued"] is not null && order.CancelledAt > order["begun"]!.FirstSeen + PlannedWait ? ["begun", "continued"] : ["begun"];

    private sealed class Workflow(Uri effects, TimeSpan delay) : WorkflowDefinition<OrderRequest>
    {
        protected override void Build(IWorkflowBuilder<OrderRequest> workflow)
        {
            var steps = new EffectSteps<OrderRequest>(workflow, effects, workflow.From(request => request.Order));
            steps.Send(workflow, "begun");
            workflow.Delay(duration: delay);
            steps.Send(workflow, "continued");
        }
    }
}
