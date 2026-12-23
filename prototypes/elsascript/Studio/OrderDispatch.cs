using Elsa.Workflows.Design.Core.Authoring;

namespace Innovation.Studio;

internal sealed class OrderDispatch : WorkflowDefinition<string, string>
{
    protected override void Build(IWorkflowBuilder<string, string> workflow)
    {
        workflow.Add<CheckStock, bool>("inventory.check@1", nodeId: "Check stock");
        workflow.Add<ReserveStock, string>("inventory.reserve@1", nodeId: "Reserve stock");
        workflow.Add<NotifyWarehouse, string>("warehouse.notify@1", nodeId: "Notify warehouse");
        workflow.Return(workflow.Value("Sent"));
    }

    private sealed class CheckStock;
    private sealed class ReserveStock;
    private sealed class NotifyWarehouse;
}
