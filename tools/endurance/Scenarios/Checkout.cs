using Elsa.Endurance.Cluster;
using Elsa.Endurance.Orders;
using Elsa.Workflows;

namespace Elsa.Endurance.Scenarios;

/// <summary>An HTTP request starts the run, two background jobs run at the same time, and a last job uses both results.</summary>
internal sealed class Checkout : Scenario
{
    public override string Name => "checkout";
    public override double Share => 4;

    public override Task PublishAsync(ElsaClient elsa, Uri effects, CancellationToken cancellationToken) => elsa.PublishAsync(Name, new Workflow(effects), cancellationToken);

    public override async Task DriveAsync(Order order, ElsaClient elsa, CancellationToken cancellationToken) =>
        order.Start = await elsa.CallAsync($"checkout/{order.Id}", new { }, cancellationToken);

    public override IReadOnlyCollection<string> Steps(Order order) => ["reserve", "charge", "confirm"];

    public override IEnumerable<string> Check(Order order) => Expect(order, "confirm", order["reserve"]!.Receipt, order["charge"]!.Receipt);

    private sealed class Workflow(Uri effects) : WorkflowDefinition<NoRequest>
    {
        protected override void Build(IWorkflowBuilder<NoRequest> workflow)
        {
            var request = workflow.HttpEndpoint(path: "checkout/{order}", supportedMethods: (string[])["POST"], canStartWorkflow: true);
            var order = workflow.Variable<string>("order");
            workflow.Set(order, workflow.Expression<string>("JavaScript", "args.route.order", ("route", request.Outputs.RouteData)));
            workflow.WriteHttpResponse(statusCode: 202);

            var steps = new EffectSteps<NoRequest>(workflow, effects, order.Value);
            var reservation = workflow.Variable<string>("reservation");
            var payment = workflow.Variable<string>("payment");
            workflow.Parallel(
                branch => branch.Set(reservation, steps.Send(branch, "reserve").Outputs.ResponseBody),
                branch => branch.Set(payment, steps.Send(branch, "charge").Outputs.ResponseBody));
            steps.Send(workflow, "confirm", ("reservation", reservation.Value), ("payment", payment.Value));
        }
    }
}
