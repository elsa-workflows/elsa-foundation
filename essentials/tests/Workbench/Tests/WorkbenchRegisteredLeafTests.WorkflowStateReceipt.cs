using System.Text.Json.Nodes;
using Xunit;

namespace Elsa.Workbench.Tests;

public sealed partial class WorkbenchRegisteredLeafTests
{
    [Fact]
    public async Task Committed_workflow_changes_identify_the_writer_in_activity_and_timeline_after_restart()
    {
        const string output = "receiptWitness";
        await using var host = await WorkbenchProcess.StartAsync(WorkbenchShell.Development);
        using var client = await SignInAsync(host);
        var scriptVersion = await ActivityVersionAsync(client, "Elsa.RunJavaScript");
        var flowchartVersion = await ActivityVersionAsync(client, "Elsa.Flowchart");
        var completeId = await StartAsync();
        var faultId = await StartAsync("workflowState.setOutput('receiptWitness', 100); throw new Error('Deliberate fault');");
        var before = await InspectAsync(client, completeId, faulted: false);
        var beforeFault = await InspectAsync(client, faultId, faulted: true);

        await using var restarted = await host.CrashAndRestartAsync();
        using var resumed = await SignInAsync(restarted);
        Assert.True(JsonNode.DeepEquals(before, await InspectAsync(resumed, completeId, faulted: false)));
        Assert.True(JsonNode.DeepEquals(beforeFault, await InspectAsync(resumed, faultId, faulted: true)));

        async Task<string> StartAsync(string? fault = null)
        {
            var activities = new List<object>
            {
                Script("seed", """
                    workflowState.setOutput('receiptWitness', 2);
                    workflowState.setCorrelationId('correlation-sentinel');
                    workflowState.setInstanceName('name-sentinel');
                    return true;
                    """),
                Script("observe", "return 1;"),
                Script("clear", "workflowState.setCorrelationId(null); workflowState.setInstanceName(null); return true;")
            };
            var connections = new List<object> { Edge("seed", "observe"), Edge("observe", "clear") };
            if (fault is not null)
            {
                activities.Add(Script("fault", fault));
                connections.Add(Edge("clear", "fault"));
            }

            var root = new
            {
                nodeId = "root", activityVersionId = flowchartVersion, inputs = Array.Empty<object>(), outputs = Array.Empty<object>(),
                structure = new
                {
                    kind = "elsa.flowchart.structure", schemaVersion = "1.0.0",
                    payload = new { activities, startNodeId = "seed", connections, nodeMetadata = new { }, connectionMetadata = new { } }
                }
            };
            var definition = await SendAsync(client, HttpMethod.Post, "/design/workflows/definitions/submit", new
            {
                name = $"Committed workflow changes {Guid.NewGuid():N}",
                state = new
                {
                    variables = Array.Empty<object>(), inputs = Array.Empty<object>(),
                    outputs = new[] { new { referenceKey = output, name = output, type = new { alias = "Int32", collectionKind = "single" } } },
                    strategyOptions = new { persistenceMode = "Durable" },
                    rootActivity = root
                }
            });
            var publication = await SendAsync(client, HttpMethod.Post,
                $"/publishing/workflows/{(string)definition["version"]!["id"]!}/publish", new { });
            var start = await SendAsync(client, HttpMethod.Post, $"/runtime/workflows/executables/{(string)publication["artifactId"]!}/execute",
                new { sourceReferenceId = (string)publication["sourceReferenceId"]!, inputs = new { } });
            return (string)start["workflowExecutionId"]!;
        }

        async Task<JsonNode> InspectAsync(HttpClient inspectionClient, string id, bool faulted)
        {
            var run = await WaitForTerminalAsync(inspectionClient, id);
            Assert.Equal(faulted ? "Faulted" : "Completed", (string?)run["instance"]?["status"]);
            if (!faulted)
                Assert.Equal(2, (int?)run["outputs"]?[output]?["value"]);
            Assert.Null(run["instance"]?["correlationId"]);
            Assert.Null(run["instance"]?["instanceName"]);
            var activityPath = $"/runtime/workflows/instances/{id}/activity-executions";
            var timeline = await SendAsync(inspectionClient, HttpMethod.Get, activityPath);
            var activities = timeline["items"]!.AsArray().Select(row => Assert.IsType<JsonObject>(row!["execution"])).ToArray();
            Assert.Single(activities, row => (string?)row["authoredActivityId"] == "seed");
            var history = await SendAsync(inspectionClient, HttpMethod.Get, $"/runtime/workflows/instances/{id}/history?name=ActivityCompleted&limit=50");
            var receipts = new JsonObject();
            foreach (var activity in activities)
            {
                var node = (string)activity["authoredActivityId"]!;
                var activityId = (string)activity["activityExecutionId"]!;
                string[] expected = node switch
                {
                    "seed" => ["outputs", "correlationId", "instanceName"],
                    "clear" => ["correlationId", "instanceName"],
                    _ => []
                };
                var detail = await SendAsync(inspectionClient, HttpMethod.Get, $"{activityPath}/{activityId}");
                Assert.Equal(activityId, (string?)detail["activityExecutionId"]);
                Assert.Equal(expected, activity["workflowStateEffects"]!.AsArray().Select(kind => (string)kind!));
                Assert.True(JsonNode.DeepEquals(activity["workflowStateEffects"], detail["workflowStateEffects"]));
                Assert.True(JsonNode.DeepEquals(activity["workflowStateEffectReceipts"], detail["workflowStateEffectReceipts"]));
                var detailReceipts = detail["workflowStateEffectReceipts"]!.AsArray();
                if (expected.Length == 0)
                    Assert.Empty(detailReceipts);
                else
                {
                    Assert.Equal("Completed", (string?)activity["status"]);
                    var receipt = Assert.IsType<JsonObject>(Assert.Single(detailReceipts));
                    Assert.Equal(["acceptedAt", "attemptId", "kinds", "transition"], receipt.Select(item => item.Key).Order(StringComparer.Ordinal));
                    Assert.Equal("Completion", (string?)receipt["transition"]);
                    Assert.StartsWith(activityId + ":attempt:", (string)receipt["attemptId"]!, StringComparison.Ordinal);
                    Assert.Equal(expected, receipt["kinds"]!.AsArray().Select(kind => (string)kind!));
                    if (node == "seed")
                    {
                        Assert.Equal("Done", (string?)Assert.Single(activity["outcomeNames"]!.AsArray()));
                        Assert.True(JsonNode.DeepEquals(activity["outcomeNames"], detail["outcomeNames"]));
                        var completion = Assert.Single(history["items"]!.AsArray(),
                            entry => (string?)entry?["activityExecutionId"] == activityId);
                        Assert.Equal(id, (string?)completion!["workflowExecutionId"]);
                        Assert.Equal("seed", (string?)completion["executableNodeId"]);
                        Assert.Equal("CommittedTransition", (string?)completion["authority"]);
                        Assert.Equal(receipt["acceptedAt"]!.GetValue<DateTimeOffset>(), completion["occurredAt"]!.GetValue<DateTimeOffset>());
                        var outcomes = JsonNode.Parse((string)completion["metadata"]!["history.outcomeNames"]!)!.AsArray();
                        Assert.Equal("Done", (string?)Assert.Single(outcomes));
                    }
                }
                receipts.Add(activityId, detailReceipts.DeepClone());
            }
            if (faulted)
                Assert.Contains(activities, row => (string?)row["authoredActivityId"] == "fault" && (string?)row["status"] == "Faulted");
            Assert.Single(activities, row => (string?)row["authoredActivityId"] == "clear");
            return receipts;
        }

        object Script(string nodeId, string source) => new
        {
            nodeId, activityVersionId = scriptVersion,
            inputs = new[] { Binding("script", source) },
            outputs = Array.Empty<object>()
        };

        static object Edge(string from, string to) =>
            new { id = from + "-" + to, source = new { nodeId = from, port = "Done" }, target = new { nodeId = to } };
    }
}
