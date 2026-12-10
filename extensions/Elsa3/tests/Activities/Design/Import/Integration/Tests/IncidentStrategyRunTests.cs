using System.Net;
using System.Text.Json.Nodes;
using Elsa.Workflows.Runtime.Core.Constants;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa3.Activities.Design.Import.Integration.Tests.Support;
using Elsa3.Models;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Elsa3.Activities.Design.Import.Integration.Tests;

/// <summary>
/// Real import, publication and execution of an Elsa 3 workflow's incident strategy (#6068), against the Elsa 3.6.3
/// reference run (https://github.com/elsa-workflows/elsa-foundation/pull/5662#issuecomment-7445840236): an explicit
/// strategy wins over the host default, and an omitted one takes the Elsa 4 host's default, as it took the Elsa 3 host's.
/// Under ContinueWithIncidents the faulted activity ends with its incident, its siblings carry on, and the run completes
/// (ADR 0101 decision 3, #6823).
/// </summary>
public sealed class IncidentStrategyRunTests
{
    private const string Fault = "Elsa.Workflows.IncidentStrategies.FaultStrategy, Elsa.Workflows.Core";
    private const string Continue = "Elsa.Workflows.IncidentStrategies.ContinueWithIncidentsStrategy, Elsa.Workflows.Core";

    /// <summary>
    /// <c>acme.import-orders</c> imports order lines side by side, and line 2 waits for its approval first. Under
    /// ContinueWithIncidents, here on a host whose default is Fault, the failing line raises an incident that stays open
    /// and the run carries on: once the strategy has handled the incident, a separate workflow publishes the approval, and
    /// the run resumes and imports line 2.
    /// </summary>
    [Fact]
    public async Task A_failing_line_raises_an_incident_and_the_run_continues()
    {
        await using var host = await Elsa3ImportHost.StartAsync();
        var orders = ImportOrders(Continue);
        orders["root"]!["activities"]![1] = Activity("line-2", "Elsa.Sequence", ("activities", new JsonArray(
            Activity("line-2-approval", "Elsa.Event", ("eventName", Literal(ApprovalEvent))),
            Activity("line-2-import", "Elsa.WriteLine", ("text", Literal("Order line 2 imported."))))));
        var approver = ImportOrders(null);
        approver["id"] = "approve-line-2-v1"; approver["definitionId"] = "acme.approve-line-2"; approver["name"] = "acme.approve-line-2";
        approver["description"] = "Test-owned workflow: approves order line 2.";
        approver["root"] = Activity("approve", "Elsa.PublishEvent", ("eventName", Literal(ApprovalEvent)));
        var (items, apply) = await Import(host, orders, approver);
        Assert.Equal(HttpStatusCode.Created, apply.StatusCode);
        var workflow = await host.PublishWorkflowAsync(VersionOf(items, "import-orders-v1"));
        var approve = await host.PublishWorkflowAsync(VersionOf(items, "approve-line-2-v1"));

        var execution = await host.ExecuteAsync(workflow);
        var waiting = await WaitForAsync(host, execution, state => Resolved(state, "line-1") && Suspended(state, "line-2-approval"));
        LineOneIncident(waiting);
        Assert.Equal(WorkflowExecutionStatus.Running, waiting.Workflow?.Status);

        Assert.Equal(WorkflowExecutionStatus.Completed, (await host.RunAsync(approve)).Workflow?.Status);
        var run = await WaitForAsync(host, execution, state => Completed(state, "line-2-import"));

        run = await WaitForAsync(host, execution, state => state.Workflow?.Status == WorkflowExecutionStatus.Completed);
        LineOneIncident(run);
    }

    /// <summary>
    /// <c>acme.import-orders</c> as an Elsa 3 flowchart: the start forks to line 1, which faults, and to a wait for the
    /// warehouse, after which line 2 is imported. Under ContinueWithIncidents nothing connected after line 1 runs, the
    /// warehouse event resumes the other branch, line 2 is imported and the run completes with line 1's incident.
    /// </summary>
    [Fact]
    public async Task A_flowchart_routes_its_other_branch_after_a_fault_and_completes()
    {
        await using var host = await Elsa3ImportHost.StartAsync();
        var orders = ImportOrders(Continue);
        orders["root"] = Activity("root", "Elsa.Flowchart",
            ("activities", new JsonArray(
                Activity("start", "Elsa.WriteLine", ("text", Literal("Importing orders."))),
                Activity("line-1", "Elsa.Fault", ("message", Literal("Order line 1 is invalid."))),
                Activity("after-line-1", "Elsa.WriteLine", ("text", Literal("never"))),
                Activity("warehouse", "Elsa.Event", ("eventName", Literal(WarehouseEvent))),
                Activity("line-2", "Elsa.WriteLine", ("text", Literal("Order line 2 imported."))))),
            ("variables", new JsonArray()),
            ("connections", new JsonArray(
                Connection("start", "line-1"), Connection("start", "warehouse"),
                Connection("line-1", "after-line-1"), Connection("warehouse", "line-2"))));
        var warehouse = ImportOrders(null);
        warehouse["id"] = "warehouse-ready-v1"; warehouse["definitionId"] = "acme.warehouse-ready"; warehouse["name"] = "acme.warehouse-ready";
        warehouse["description"] = "Test-owned workflow: reports the warehouse ready.";
        warehouse["root"] = Activity("ready", "Elsa.PublishEvent", ("eventName", Literal(WarehouseEvent)));
        var (items, apply) = await Import(host, orders, warehouse);
        Assert.Equal(HttpStatusCode.Created, apply.StatusCode);
        var workflow = await host.PublishWorkflowAsync(VersionOf(items, "import-orders-v1"));
        var ready = await host.PublishWorkflowAsync(VersionOf(items, "warehouse-ready-v1"));

        var execution = await host.ExecuteAsync(workflow);
        var waiting = await WaitForAsync(host, execution, state => Resolved(state, "line-1") && Suspended(state, "warehouse"));
        Assert.Equal(WorkflowExecutionStatus.Running, waiting.Workflow?.Status);

        Assert.Equal(WorkflowExecutionStatus.Completed, (await host.RunAsync(ready)).Workflow?.Status);
        var run = await WaitForAsync(host, execution, state => state.Workflow?.Status == WorkflowExecutionStatus.Completed);

        Assert.True(Completed(run, "line-2"), run.Describe());
        Assert.False(Completed(run, "after-line-1"), run.Describe());
        LineOneIncident(run);
    }

    /// <summary>
    /// The Elsa 3.6.3 reference matrix: explicit Fault on a ContinueWithIncidents host faults, explicit
    /// ContinueWithIncidents on a Fault host carries on and completes, and an omitted strategy follows the host either way.
    /// </summary>
    [Theory]
    [InlineData(Fault, "ContinueWithIncidents", true)]
    [InlineData(Continue, "Fault", false)]
    [InlineData(null, "ContinueWithIncidents", false)]
    [InlineData(null, "Fault", true)]
    public async Task An_explicit_strategy_wins_and_an_omitted_one_follows_the_host(string? strategy, string hostDefault, bool faults)
    {
        await using var host = await Elsa3ImportHost.StartAsync(configureServices: services => services.AddSingleton(new IncidentStrategyCatalogOptions
        {
            DefaultStrategy = hostDefault == "Fault" ? IncidentStrategyBuiltIns.FaultReference : IncidentStrategyBuiltIns.ContinueWithIncidentsReference
        }));
        var workflow = await ImportAndPublish(host, ImportOrders(strategy));

        var run = await WaitForAsync(host, await host.ExecuteAsync(workflow), state =>
            Resolved(state, "line-1") && Completed(state, "line-2") &&
            state.Workflow?.Status == (faults ? WorkflowExecutionStatus.Faulted : WorkflowExecutionStatus.Completed));

        LineOneIncident(run);
    }

    /// <summary>A custom incident strategy or a start-limiting activation strategy is refused at the import, with guidance.</summary>
    [Theory]
    [InlineData("incidentStrategyType", "Acme.Incidents.NotifyOperationsStrategy, Acme.Incidents", "write it as an Elsa 4 incident strategy")]
    [InlineData("activationStrategyType", "Elsa.Workflows.Runtime.ActivationValidators.SingletonStrategy, Elsa.Workflows.Runtime",
        "activation strategy to Always and export again")]
    public async Task An_option_with_no_Elsa4_counterpart_is_refused_at_the_import(string option, string value, string guidance)
    {
        await using var host = await Elsa3ImportHost.StartAsync();
        var source = ImportOrders(null);
        source["options"]![option] = value;

        var (items, apply) = await Import(host, source);

        Assert.Single(items);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, apply.StatusCode);
        Assert.Contains(Elsa3ActivityDiagnosticCodes.WorkflowOptionUnsupported, apply.DiagnosticCodes);
        var body = apply.Body.ToJsonString();
        Assert.Contains($"$.options.{option}", body, StringComparison.Ordinal);
        Assert.Contains(guidance, body, StringComparison.Ordinal);
        Assert.DoesNotContain(value, body, StringComparison.Ordinal);
    }

    /// <summary>A commit strategy imports, publishes and runs; the receipt names what Elsa 4 does instead.</summary>
    [Fact]
    public async Task A_commit_strategy_imports_with_a_warning_on_the_receipt()
    {
        await using var host = await Elsa3ImportHost.StartAsync();
        var source = ImportOrders(null);
        source["options"]!["commitStrategyName"] = "ActivityExecuted";
        source["root"] = Activity("root", "Elsa.WriteLine", ("text", Literal("imported")));

        var (items, apply) = await Import(host, source);

        Assert.Equal(HttpStatusCode.Created, apply.StatusCode);
        var warning = Assert.Single(apply.Body["warnings"]!.AsArray(), warning => (string?)warning!["code"] == Elsa3ActivityDiagnosticCodes.CommitStrategyNotCarried);
        Assert.Contains("persistence mode", (string?)warning!["guidance"], StringComparison.Ordinal);
        var run = await host.RunAsync(await host.PublishWorkflowAsync(Elsa3ImportHost.Required(Assert.Single(items), "workflowVersionId")));
        Assert.Equal(WorkflowExecutionStatus.Completed, run.Workflow?.Status);
    }

    private const string ApprovalEvent = "orders.line-2.approved";
    private const string WarehouseEvent = "orders.warehouse.ready";

    private static JsonObject Connection(string source, string target) => new()
    {
        ["source"] = new JsonObject { ["activity"] = source, ["port"] = "Done" },
        ["target"] = new JsonObject { ["activity"] = target, ["port"] = "In" },
    };

    private static string VersionOf(IReadOnlyList<JsonNode> items, string sourceVersionId) =>
        Elsa3ImportHost.Required(items.Single(item => Elsa3ImportHost.Required(item, "sourceVersionId") == sourceVersionId), "workflowVersionId");

    private static bool Suspended(RunState run, string nodeId) =>
        run.Activities.Any(activity => activity.AuthoredActivityId == nodeId && activity.Status == ActivityExecutionStatus.Running);

    private static bool Resolved(RunState run, string nodeId) =>
        run.Activities.Any(activity => activity.AuthoredActivityId == nodeId && activity.IncidentCount > 0);

    /// <summary>
    /// The failing line's incident. Elsa 4's parallel join can no longer succeed once a line faults, so the root may raise
    /// a second incident under the same strategy; the assertions are about the line.
    /// </summary>
    private static void LineOneIncident(RunState run)
    {
        var lines = run.Activities.Where(activity => activity.AuthoredActivityId == "line-1").ToArray();
        Assert.True(lines.Length == 1 && lines[0].IncidentCount == 1, run.Describe());
    }

    private static bool Completed(RunState run, string nodeId) =>
        run.Activities.Any(activity => activity.AuthoredActivityId == nodeId && activity.Status == ActivityExecutionStatus.Completed);

    private static async Task<RunState> WaitForAsync(Elsa3ImportHost host, string workflowExecutionId, Func<RunState, bool> done)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(60);
        while (true)
        {
            var run = await host.ReadRunAsync(workflowExecutionId);
            if (done(run))
                return run;
            Assert.True(DateTimeOffset.UtcNow < deadline, $"{run.Describe()} ({run.Workflow?.SubStatus}); incidents {string.Join(", ", run.Activities.Select(activity => $"{activity.AuthoredActivityId}={activity.IncidentCount}"))}");
            await Task.Delay(100);
        }
    }

    private static async Task<PublishedWorkflow> ImportAndPublish(Elsa3ImportHost host, JsonObject source)
    {
        var (items, apply) = await Import(host, source);
        Assert.Equal(HttpStatusCode.Created, apply.StatusCode);
        return await host.PublishWorkflowAsync(Elsa3ImportHost.Required(Assert.Single(items), "workflowVersionId"));
    }

    private static async Task<(IReadOnlyList<JsonNode> Items, ApplyResponse Apply)> Import(Elsa3ImportHost host, params JsonObject[] sources)
    {
        var handle = await host.UploadCollectionJsonAsync(new JsonArray(sources.Select(JsonNode (source) => source).ToArray()).ToJsonString());
        var (plan, items) = await host.AnalyzeAsync(handle);
        return (items, await host.ApplyAsync(handle, plan, "import-orders", sources.Select(source => (string)source["id"]!).ToArray()));
    }

    /// <summary>Two order lines side by side: line 1 faults, line 2 is imported.</summary>
    private static JsonObject ImportOrders(string? incidentStrategy)
    {
        var source = JsonNode.Parse(Elsa3ImportHost.Collection("fault-target"))!.AsArray()[0]!.DeepClone().AsObject();
        source["id"] = "import-orders-v1"; source["definitionId"] = "acme.import-orders"; source["name"] = "acme.import-orders";
        source["description"] = "Test-owned workflow: imports two order lines; the first faults.";
        if (incidentStrategy is not null)
            source["options"]!["incidentStrategyType"] = incidentStrategy;
        source["root"] = Activity("root", "Elsa.Parallel", ("activities", new JsonArray(
            Activity("line-1", "Elsa.Fault", ("message", Literal("Order line 1 is invalid."))),
            Activity("line-2", "Elsa.WriteLine", ("text", Literal("Order line 2 imported."))))));
        return source;
    }

    private static JsonObject Literal(string value, string type = "String") => new()
    {
        ["typeName"] = type, ["expression"] = new JsonObject { ["type"] = "Literal", ["value"] = value }
    };

    private static JsonObject Activity(string id, string type, params (string Key, JsonNode Value)[] properties)
    {
        var node = new JsonObject { ["id"] = id, ["nodeId"] = id, ["name"] = id, ["type"] = type, ["version"] = 1,
            ["customProperties"] = new JsonObject(), ["metadata"] = new JsonObject() };
        foreach (var (key, value) in properties) node[key] = value;
        return node;
    }
}
