using Elsa.Endurance.Cluster;
using Elsa.Endurance.Orders;
using Elsa.Workflows;

namespace Elsa.Endurance.Scenarios;

/// <summary>The caller cancels a run that waits. Once Elsa confirms that, the rest of the run may never happen.</summary>
internal sealed class Cancellation : Scenario
{
    private PublishedWorkflow _workflow = null!;

    public override string Name => "cancellation";
    public override TimeSpan PlannedWait => TimeSpan.FromMinutes(3);

    public override async Task PublishAsync(ElsaClient elsa, Uri effects, CancellationToken cancellationToken) => _workflow = await elsa.PublishAsync(Name, new Workflow(effects, PlannedWait), cancellationToken);

    public override async Task DriveAsync(Order order, ElsaClient elsa, CancellationToken cancellationToken)
    {
        (order.Start, var run) = await elsa.StartAsync(_workflow, new OrderRequest(order.Id), order.Id, cancellationToken);
        while (order["begun"] is null) await Task.Delay(100, cancellationToken);
        while (order["continued"] is null)
        {
            if (await elsa.CancelAsync(run!, cancellationToken))
            {
                order.IsCancelled = true;
                return;
            }

            await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken);
        }
    }

    public override IReadOnlyCollection<string> Steps(Order order) => order.IsCancelled ? ["begun"] : ["begun", "continued"];

    public override IEnumerable<string> Check(Order order)
    {
        if (!order.IsCancelled) yield return $"Elsa did not cancel the run within {PlannedWait}.";
    }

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
