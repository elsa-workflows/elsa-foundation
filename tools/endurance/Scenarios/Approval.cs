using Elsa.Endurance.Checks;
using Elsa.Endurance.Cluster;
using Elsa.Endurance.Orders;
using Elsa.Workflows;

namespace Elsa.Endurance.Scenarios;

/// <summary>A run waits for an event, which another workflow publishes once the wait is stored.</summary>
internal sealed class Approval(EngineDatabase database) : Scenario
{
    private const string EventName = "order-approved";
    private PublishedWorkflow _workflow = null!;

    public override string Name => "approval";
    public override double Share => 2;

    public override async Task PublishAsync(ElsaClient elsa, Uri effects, CancellationToken cancellationToken)
    {
        _workflow = await elsa.PublishAsync(Name, new Workflow(effects), cancellationToken);
        await elsa.PublishAsync("approve", new ApproveWorkflow(), cancellationToken);
    }

    public override async Task DriveAsync(Order order, ElsaClient elsa, CancellationToken cancellationToken)
    {
        (order.Start, var run) = await elsa.StartAsync(_workflow, new OrderRequest(order.Id), order.Id, cancellationToken);
        await database.WaitForSubscriptionAsync(run!, cancellationToken);

        // An unclear answer is asked again. When both events arrive, the second one finds nobody waiting.
        while (await elsa.CallAsync($"approve/{order.Id}", new { }, cancellationToken) is not Answer.Accepted)
            await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken);
    }

    public override IReadOnlyCollection<string> Steps(Order order) => ["request", "approved"];

    public override IEnumerable<string> Check(Order order) => Expect(order, "approved", order["request"]!.Receipt, order.Id);

    private sealed class Workflow(Uri effects) : WorkflowDefinition<OrderRequest>
    {
        protected override void Build(IWorkflowBuilder<OrderRequest> workflow)
        {
            var order = workflow.From(request => request.Order);
            workflow.SetCorrelationId(order);
            var steps = new EffectSteps<OrderRequest>(workflow, effects, order);
            var request = steps.Send(workflow, "request");
            var approval = workflow.Event(eventName: EventName, correlationId: order, canStartWorkflow: false);
            steps.Send(workflow, "approved", ("request", request.Outputs.ResponseBody), ("approval", approval.Outputs.Payload));
        }
    }

    private sealed class ApproveWorkflow : WorkflowDefinition<NoRequest>
    {
        protected override void Build(IWorkflowBuilder<NoRequest> workflow)
        {
            var request = workflow.HttpEndpoint(path: "approve/{order}", supportedMethods: (string[])["POST"], canStartWorkflow: true);
            var order = workflow.Variable<string>("order");
            workflow.Set(order, workflow.Expression<string>("JavaScript", "args.route.order", ("route", request.Outputs.RouteData)));
            workflow.PublishEvent(
                eventName: EventName,
                correlationId: order.Value,
                payload: workflow.Expression<System.Text.Json.JsonElement?>("JavaScript", "args.order", ("order", order.Value)));
            workflow.WriteHttpResponse(statusCode: 202);
        }
    }
}
