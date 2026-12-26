using System.Net;
using System.Text;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa3.Activities.Design.Import.Integration.Tests.Support;
using Xunit;

namespace Elsa3.Activities.Design.Import.Integration.Tests;

/// <summary>
/// A reusable body that waits (spec 246 guidance review, G6, R-19): Elsa 3 suspends inside a workflow-as-activity and
/// resumes there. An imported reusable activity does the same when its graph body suspends on a Delay, a mid-flow Event or
/// a mid-flow HTTP Endpoint, so the import does not refuse waits. The readiness guide (docs/reference/elsa3-migration-readiness.md) relies on this.
/// A reusable imports as its activity only, so each body runs from a generated caller (<see cref="Elsa3ImportHost.CallerOf"/>).
/// </summary>
public sealed class ReusableBodyWaitTests
{
    [Fact]
    public async Task A_reusable_body_resumes_its_delay_and_completes()
    {
        await using var host = await Elsa3ImportHost.StartAsync();
        var (apply, _, caller) = await host.ImportCalledAsync("import-waits", "waits-v1", null, "reusable-waits");
        Assert.Equal(HttpStatusCode.Created, apply.StatusCode);

        var run = await host.RunAsync(caller);

        var delay = await AssertApprovedAsync(host, caller, run);
        Assert.True(delay.CompletedAt - delay.StartedAt >= TimeSpan.FromSeconds(2), $"Delay ran from {delay.StartedAt:O} to {delay.CompletedAt:O}.");
    }

    /// <summary>The event is raised the way Elsa 3 workflows raise it: by an imported Publish Event, with or without a payload (#3107).</summary>
    [Theory]
    [InlineData("publish-event-publisher")]
    [InlineData("publish-event-publisher-payload")]
    public async Task A_reusable_body_resumes_when_an_imported_publisher_raises_its_event(string publisherFixture)
    {
        await using var host = await Elsa3ImportHost.StartAsync();
        var (apply, items, caller) = await host.ImportCalledAsync(
            $"import-waits-event-{publisherFixture}", "waits-event-v1", null, "reusable-waits-event", publisherFixture);
        Assert.Equal(HttpStatusCode.Created, apply.StatusCode);
        var publisher = await host.PublishWorkflowAsync(Elsa3ImportHost.Required(
            items.Single(item => Elsa3ImportHost.Required(item, "sourceVersionId") == $"{publisherFixture}-v1"), "workflowVersionId"));
        var waiting = await host.ExecuteAsync(caller);
        await host.WaitForActiveNodeAsync(waiting, await host.ResolveBodyNodeIdAsync(caller, "wait"));

        var published = await host.RunAsync(publisher);
        Assert.True(published.Workflow?.Status == WorkflowExecutionStatus.Completed, published.Describe());
        await AssertApprovedAsync(host, caller, await host.WaitForSettledAsync(waiting));
    }

    [Fact]
    public async Task A_reusable_body_waits_for_and_resumes_from_an_actual_http_request()
    {
        await using var host = await Elsa3ImportHost.StartAsync(withHttp: true);
        var (apply, _, caller) = await host.ImportCalledAsync("import-waits-http", "waits-http-v1", null, "reusable-waits-http");
        Assert.Equal(HttpStatusCode.Created, apply.StatusCode);
        var waiting = await host.ExecuteAsync(caller);
        await host.WaitForActiveNodeAsync(waiting, await host.ResolveBodyNodeIdAsync(caller, "wait"));

        using var response = await host.Client.PostAsync("workflows/http/orders/approve", new StringContent("{}", Encoding.UTF8, "application/json"));
        Assert.True(response.StatusCode == HttpStatusCode.NoContent, $"{(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        await AssertApprovedAsync(host, caller, await host.WaitForSettledAsync(waiting));
    }

    private static async Task<ActivityExecutionInspectionSummaryProjection> AssertApprovedAsync(
        Elsa3ImportHost host, PublishedWorkflow caller, RunState run)
    {
        Assert.True(run.Workflow?.Status == WorkflowExecutionStatus.Completed, run.Describe());
        var waitId = await host.ResolveBodyNodeIdAsync(caller, "wait");
        var approvalId = await host.ResolveBodyNodeIdAsync(caller, "approved");
        var wait = Assert.Single(run.Activities, activity => activity.ExecutableNodeId == waitId);
        Assert.Equal(ActivityExecutionStatus.Completed, wait.Status);
        Assert.Contains(run.Activities, activity => activity.ExecutableNodeId == approvalId);
        return wait;
    }
}
