using System.Diagnostics;
using System.Net;
using System.Text.Json.Nodes;
using Xunit;

namespace Elsa.Workbench.Tests;

public sealed partial class WorkbenchRegisteredLeafTests
{
    [Fact]
    public async Task Registered_javascript_reads_the_committed_instance_name_after_a_pending_run_restarts()
    {
        const string instanceName = "Name before restart";
        const string output = "observedName";
        const string route = "instance-name-restart";
        var type = new { alias = "String", collectionKind = "single" };
        await using var host = await WorkbenchProcess.StartAsync(WorkbenchShell.Development);
        using var client = await SignInAsync(host);
        var definition = await SendAsync(client, HttpMethod.Post, "/design/workflows/definitions/submit", new
        {
            name = "Read the retained name from registered JavaScript",
            state = new
            {
                variables = Array.Empty<object>(),
                inputs = Array.Empty<object>(),
                outputs = new[] { new { referenceKey = output, name = output, type } },
                strategyOptions = new { persistenceMode = "Durable" },
                rootActivity = new
                {
                    nodeId = "root", activityVersionId = await ActivityVersionAsync(client, "Elsa.Flowchart"),
                    inputs = Array.Empty<object>(), outputs = Array.Empty<object>(),
                    structure = new
                    {
                        kind = "elsa.flowchart.structure", schemaVersion = "1.0.0",
                        payload = new
                        {
                            startNodeId = "seed",
                            activities = new object[]
                            {
                                new
                                {
                                    nodeId = "seed", activityVersionId = "elsa.intrinsic.set-instance-name@1",
                                    intrinsic = new { kind = "SetInstanceName", valueInputKey = "value", valueType = type },
                                    inputs = new[] { Binding("value", instanceName) }, outputs = Array.Empty<object>()
                                },
                                Activity("wait", await ActivityVersionAsync(client, "Elsa.HttpEndpoint"),
                                    Binding("Path", route), Binding("CanStartWorkflow", false), Binding("SupportedMethods", new[] { "POST" })),
                                Activity("read", await ActivityVersionAsync(client, "Elsa.RunJavaScript"),
                                    Binding("script", "workflowState.setOutput('observedName', workflowState.getInstanceName() ?? 'missing'); return true;"))
                            },
                            connections = new[] { Edge("seed", "wait"), Edge("wait", "read") },
                            nodeMetadata = new { }, connectionMetadata = new { }
                        }
                    }
                }
            }
        });
        var publication = await SendAsync(client, HttpMethod.Post,
            $"/publishing/workflows/{(string)definition["version"]!["id"]!}/publish", new { });
        var artifactId = (string)publication["artifactId"]!;
        var start = await SendAsync(client, HttpMethod.Post, $"/runtime/workflows/executables/{artifactId}/execute",
            new { sourceReferenceId = (string)publication["sourceReferenceId"]! });
        var id = (string)start["workflowExecutionId"]!;
        var runPath = $"/runtime/workflows/instances/{id}";
        var waitId = await PendingWaitAsync(client);

        await using var restarted = await host.CrashAndRestartAsync();
        using var resumed = await SignInAsync(restarted);
        Assert.Equal(waitId, await PendingWaitAsync(resumed));
        using var wake = await resumed.PostAsync($"/workflows/http/{route}", null);
        Assert.Equal(HttpStatusCode.NoContent, wake.StatusCode);

        var completed = await WaitForTerminalAsync(resumed, id);
        Assert.Equal(id, (string?)completed["instance"]?["workflowExecutionId"]);
        Assert.Equal(artifactId, (string?)completed["instance"]?["artifactId"]);
        Assert.Equal("Completed", (string?)completed["instance"]?["status"]);
        Assert.Equal(instanceName, (string?)completed["outputs"]?[output]?["value"]);

        async Task<string> PendingWaitAsync(HttpClient inspectionClient)
        {
            var elapsed = Stopwatch.StartNew();
            do
            {
                using var response = await inspectionClient.GetAsync($"{runPath}/activity-executions");
                if (response.StatusCode != HttpStatusCode.NotFound)
                {
                    var page = await ReadAsync(response);
                    var activities = page["items"]!.AsArray().Select(row => row!["execution"]!).ToArray();
                    Assert.DoesNotContain(activities, row => (string?)row["authoredActivityId"] == "read");
                    var wait = activities.SingleOrDefault(row => (string?)row["authoredActivityId"] == "wait");
                    if ((string?)wait?["status"] is "Running" or "Waiting")
                    {
                        var waitId = (string?)wait?["activityExecutionId"];
                        Assert.False(string.IsNullOrWhiteSpace(waitId));
                        return waitId;
                    }
                }
                await Task.Delay(100);
            } while (elapsed.Elapsed < TimeSpan.FromSeconds(30));

            throw new TimeoutException($"Run '{id}' did not reach its durable HTTP wait.");
        }

        static object Activity(string nodeId, string activityVersionId, params object[] inputs) =>
            new { nodeId, activityVersionId, inputs, outputs = Array.Empty<object>() };

        static object Edge(string from, string to) =>
            new { id = from + "-" + to, source = new { nodeId = from, port = "Done" }, target = new { nodeId = to } };
    }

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
