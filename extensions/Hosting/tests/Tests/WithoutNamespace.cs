using Elsa.Activities;
using Elsa.Workflows.Design.CodeGeneration.Generated;
using Elsa.Workflows.Design.Core.Authoring;

// These classes have no namespace on purpose, as the classes in a top-level Program.cs.
public sealed record Parcel(ParcelSize Size, ParcelAddress To);

public sealed record ParcelAddress(string City);

public enum ParcelSize { Small, Large }

[Activity("Tests.RouteParcel")]
public sealed class RouteParcel : Activity<ParcelAddress>
{
    [ActivityInput]
    public ParcelAddress? To { get; set; }

    protected override ValueTask<ActivityTransition> ExecuteAsync(ActivityExecutionContext context) => ValueTask.FromResult(Complete(To!));
}

public sealed class ParcelWorkflow : WorkflowDefinition<Parcel, ParcelAddress>
{
    protected override void Build(IWorkflowBuilder<Parcel, ParcelAddress> workflow) =>
        workflow.Return(workflow.RouteParcel(to: workflow.From(parcel => parcel.To)).Result);
}
