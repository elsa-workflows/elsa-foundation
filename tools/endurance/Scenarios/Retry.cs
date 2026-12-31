using Elsa.Endurance.Cluster;
using Elsa.Endurance.Orders;
using Elsa.Workflows;

namespace Elsa.Endurance.Scenarios;

/// <summary>The outside service is unavailable a few times, and the workflow tries again until it answers.</summary>
internal sealed class Retry : Scenario
{
    private PublishedWorkflow _workflow = null!;

    public override string Name => "retry";

    public override async Task PublishAsync(ElsaClient elsa, Uri effects, CancellationToken cancellationToken) => _workflow = await elsa.PublishAsync(Name, new Workflow(effects), cancellationToken);

    public override async Task DriveAsync(Order order, ElsaClient elsa, CancellationToken cancellationToken) =>
        (order.Start, _) = await elsa.StartAsync(_workflow, new OrderRequest(order.Id), order.Id, cancellationToken);

    public override bool Accepts(Order order, string step) => step == "done" || step == $"attempt-{Attempts(order)}";

    public override IReadOnlyCollection<string> Steps(Order order) => [.. Enumerable.Range(1, Attempts(order)).Select(attempt => $"attempt-{attempt}"), "done"];

    public override IEnumerable<string> Check(Order order) => Expect(order, "done", Attempts(order));

    private static int Attempts(Order order) => order.Number % 4 + 1;

    private sealed class Workflow(Uri effects) : WorkflowDefinition<OrderRequest>
    {
        protected override void Build(IWorkflowBuilder<OrderRequest> workflow)
        {
            var steps = new EffectSteps<OrderRequest>(workflow, effects, workflow.From(request => request.Order));
            var attempt = workflow.Variable<int>("attempt");
            var status = workflow.Variable<int?>("status");
            workflow.DoWhile(body =>
            {
                body.Set(attempt, workflow.Expression<int>("JavaScript", "args.attempt + 1", ("attempt", attempt.Value)));
                body.Set(status, steps.Send(body, "attempt-${args.attempt}", ("attempt", attempt.Value)).Outputs.StatusCode);
            }, workflow.Expression<bool>("JavaScript", "args.status !== 200", ("status", status.Value)));
            steps.Send(workflow, "done", ("attempt", attempt.Value));
        }
    }
}
