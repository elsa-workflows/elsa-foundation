using System.Text.Json;
using Elsa.Activities;
using Elsa.Workflows;

namespace Elsa.PacedCalls.Cluster.ProviderTests;

public sealed record Order(string Endpoint, int Number);

/// <summary>Sends an order to an external endpoint, and reports how that ended.</summary>
public sealed class OrderWorkflow : WorkflowDefinition<Order>
{
    protected override void Build(IWorkflowBuilder<Order> workflow)
    {
        var endpoint = workflow.From(order => order.Endpoint);
        var number = workflow.From(order => order.Number);
        var call = workflow.SendPacedCall(
            endpoint: endpoint,
            request: workflow.Expression<JsonElement>("JavaScript", "({ path: 'orders/' + args.number })", ("number", number)));
        workflow.ReportOutcome(endpoint: endpoint, number: number,
            outcome: workflow.Expression<string>("JavaScript", "args.result.outcome", ("result", call.Result)));
    }
}

public sealed class ReportOutcome(ReportClient reports) : Activity<bool>
{
    public string Endpoint { get; set; } = "";
    public int Number { get; set; }
    public string Outcome { get; set; } = "";

    protected override async ValueTask<ActivityTransition> ExecuteAsync(ActivityExecutionContext context)
    {
        // A host that dies here leaves the step to another host, which reports the same step.
        await reports.SendAsync(Endpoint, new(Number, Outcome, context.RunId + context.EffectKey), context.CancellationToken);
        return Complete(true);
    }
}
