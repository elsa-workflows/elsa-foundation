using Elsa.Endurance.Cluster;
using Elsa.Endurance.Orders;
using Elsa.Workflows;

namespace Elsa.Endurance.Scenarios;

/// <summary>
/// A loop keeps a running total in a variable, in Durable mode. A pass that is lost, or counted twice after a crash, changes the
/// total.
/// </summary>
internal sealed class Tally : Scenario
{
    private const int Passes = 10;
    private PublishedWorkflow _workflow = null!;

    public override string Name => "tally";

    public override async Task PublishAsync(ElsaClient elsa, Uri effects, CancellationToken cancellationToken) => _workflow = await elsa.PublishAsync(Name, new Workflow(effects), cancellationToken, "Durable");

    public override async Task DriveAsync(Order order, ElsaClient elsa, CancellationToken cancellationToken) =>
        (order.Start, _) = await elsa.StartAsync(_workflow, new OrderRequest(order.Id), order.Id, cancellationToken);

    public override IReadOnlyCollection<string> Steps(Order order) => [.. Enumerable.Range(1, Passes).Select(pass => $"pass-{pass}"), "total"];

    public override IEnumerable<string> Check(Order order) =>
        Enumerable.Range(1, Passes).SelectMany(pass => Expect(order, $"pass-{pass}", pass, Total(pass)))
            .Concat(Expect(order, "total", Total(Passes)));

    private static int Total(int passes) => passes * (passes + 1) / 2;

    private sealed class Workflow(Uri effects) : WorkflowDefinition<OrderRequest>
    {
        protected override void Build(IWorkflowBuilder<OrderRequest> workflow)
        {
            var steps = new EffectSteps<OrderRequest>(workflow, effects, workflow.From(request => request.Order));
            var total = workflow.Variable<int>("total");
            workflow.For(1, Passes + 1, (body, pass) =>
            {
                body.Set(total, workflow.Expression<int>("JavaScript", "args.total + args.pass", ("total", total.Value), ("pass", pass)));
                steps.Send(body, "pass-${args.pass}", ("pass", pass), ("total", total.Value));
            });
            steps.Send(workflow, "total", ("total", total.Value));
        }
    }
}
