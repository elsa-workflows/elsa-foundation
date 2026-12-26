using System.Net;
using System.Text.Json.Nodes;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa3.Activities.Design.Import.Integration.Tests.Support;
using Xunit;
using static Elsa3.Activities.Design.Import.Integration.Tests.Support.Elsa3Json;

namespace Elsa3.Activities.Design.Import.Integration.Tests;

/// <summary>An Elsa 3 flowchart that goes on with an approval or a deadline, whichever comes first, runs on the engine host.</summary>
public sealed class FirstWinsJoinRunTests
{
    [Fact]
    public async Task The_first_branch_goes_on_and_the_other_is_cancelled()
    {
        await using var host = await Elsa3ImportHost.StartAsync();
        var root = Activity("root", "Elsa.Flowchart", ("activities", new JsonArray(
            Activity("start", "Elsa.WriteLine", ("text", Input("String", "Literal", "start"))),
            Activity("fork", "Elsa.FlowFork"),
            Activity("remind", "Elsa.WriteLine", ("text", Input("String", "Literal", "remind"))),
            Activity("approved", "Elsa.Event", ("eventName", Input("String", "Literal", "order.approved"))),
            Activity("deadline", "Elsa.Delay", ("timeSpan", Input("TimeSpan", "Literal", "2.00:00:00"))),
            Activity("expired", "Elsa.WriteLine", ("text", Input("String", "Literal", "expired"))),
            Activity("join", "Elsa.FlowJoin", ("mode", Input("FlowJoinMode", "Literal", "WaitAny"))),
            Activity("end", "Elsa.WriteLine", ("text", Input("String", "Literal", "end"))))));
        root["connections"] = new JsonArray(
            Connection("start", "Done", "fork"), Connection("fork", "Done", "remind"), Connection("fork", "Done", "deadline"),
            Connection("remind", "Done", "approved"), Connection("approved", "Done", "join"),
            Connection("deadline", "Done", "expired"), Connection("expired", "Done", "join"), Connection("join", "Done", "end"));
        var publisher = JsonNode.Parse(Elsa3ImportHost.Collection("publish-event-publisher-payload"))!.AsArray()[0]!.DeepClone();
        var handle = await host.UploadCollectionJsonAsync(new JsonArray(Workflow("approval", root), publisher).ToJsonString());
        var (plan, items) = await host.AnalyzeAsync(handle);
        var applied = await host.ApplyAsync(handle, plan, "import-approval", "approval-v1", "publish-event-publisher-payload-v1");
        Assert.True(applied.StatusCode == HttpStatusCode.Created, applied.Body.ToJsonString());
        var approval = await PublishAsync("approval-v1");
        var publish = await PublishAsync("publish-event-publisher-payload-v1");

        var waiting = await host.ExecuteAsync(approval);
        await host.WaitForActiveNodeAsync(waiting, "approved");
        await host.WaitForActiveNodeAsync(waiting, "deadline");
        await host.RunAsync(publish);
        var run = await host.WaitForSettledAsync(waiting);

        Assert.True(run.Workflow?.Status == WorkflowExecutionStatus.Completed, run.Describe());
        Assert.Equal(ActivityExecutionStatus.Completed, StatusOf("approved"));
        Assert.Equal(ActivityExecutionStatus.Cancelled, StatusOf("deadline"));
        Assert.Equal(ActivityExecutionStatus.Completed, StatusOf("end"));
        Assert.DoesNotContain("expired", run.ExecutedNodeIds);

        ActivityExecutionStatus StatusOf(string nodeId) => Assert.Single(run.Activities, activity => activity.AuthoredActivityId == nodeId).Status;

        Task<PublishedWorkflow> PublishAsync(string sourceVersionId) => host.PublishWorkflowAsync(Elsa3ImportHost.Required(
            Assert.Single(items, item => Elsa3ImportHost.Required(item, "sourceVersionId") == sourceVersionId), "workflowVersionId"));
    }
}
