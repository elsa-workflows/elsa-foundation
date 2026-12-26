using System.Text.Json;
using Elsa.Endurance.Cluster;
using Elsa.Endurance.Orders;
using Elsa.Workflows;

namespace Elsa.Endurance.Scenarios;

/// <summary>A run starts child runs at the same time, waits for all of them, and uses what they returned.</summary>
internal sealed class Shipment : Scenario
{
    private static readonly string[] Parcels = ["parcel-1", "parcel-2", "parcel-3"];
    private PublishedWorkflow _workflow = null!;

    public override string Name => "shipment";
    public override TimeSpan PlannedWait => TimeSpan.FromSeconds(2);

    public override async Task PublishAsync(ElsaClient elsa, Uri effects, CancellationToken cancellationToken)
    {
        var child = await elsa.PublishAsync("parcel", new ParcelWorkflow(effects, PlannedWait), cancellationToken);
        _workflow = await elsa.PublishAsync(Name, new Workflow(effects, child.DefinitionId), cancellationToken);
    }

    public override async Task DriveAsync(Order order, ElsaClient elsa, CancellationToken cancellationToken) =>
        (order.Start, _) = await elsa.StartAsync(_workflow, new OrderRequest(order.Id), order.Id, cancellationToken);

    public override IReadOnlyCollection<string> Steps(Order order) => [.. Parcels, "shipped"];

    public override IEnumerable<string> Check(Order order) => Expect(order, "shipped", [.. Parcels.Select(parcel => order[parcel]!.Receipt)]);

    public sealed record ParcelRequest(string Order, string Parcel);

    private sealed class Workflow(Uri effects, string parcelWorkflow) : WorkflowDefinition<OrderRequest>
    {
        protected override void Build(IWorkflowBuilder<OrderRequest> workflow)
        {
            var order = workflow.From(request => request.Order);
            var receipts = Parcels.Select(parcel => workflow.Variable<string>(parcel)).ToArray();
            workflow.Parallel([.. Parcels.Select((parcel, index) => (Action<ISequenceBuilder>)(branch =>
            {
                var child = branch.DispatchWorkflow(
                    workflowDefinitionId: parcelWorkflow,
                    inputs: workflow.Expression<IReadOnlyDictionary<string, JsonElement>>("JavaScript", $"({{ order: args.order, parcel: '{parcel}' }})", ("order", order)),
                    waitForCompletion: true);
                branch.Set(receipts[index], workflow.Expression<string>("JavaScript", $"args.output.{ICodeFirstWorkflow.ResultOutputName}", ("output", child.Outputs.Output)));
            }))]);
            new EffectSteps<OrderRequest>(workflow, effects, order)
                .Send(workflow, "shipped", [.. receipts.Select((receipt, index) => ($"parcel{index}", (IWorkflowValue)receipt.Value))]);
        }
    }

    private sealed class ParcelWorkflow(Uri effects, TimeSpan packing) : WorkflowDefinition<ParcelRequest, string>
    {
        protected override void Build(IWorkflowBuilder<ParcelRequest, string> workflow)
        {
            workflow.Delay(duration: packing);
            var steps = new EffectSteps<ParcelRequest>(workflow, effects, workflow.From(request => request.Order));
            workflow.Return(steps.Send(workflow, "${args.parcel}", ("parcel", workflow.From(request => request.Parcel))).Outputs.ResponseBody);
        }
    }
}
