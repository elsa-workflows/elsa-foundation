using Xunit;

namespace Elsa.Workbench.Tests;

public sealed partial class WorkbenchRegisteredLeafTests
{
    [Theory]
    [InlineData("return 42;", true, false, false, false)]
    [InlineData("return complete(42, 'Audit');", false, false, true, false)]
    [InlineData("return complete(42, ['Approved', 'Audit']);", false, true, true, false)]
    [InlineData("return complete(42, []);", false, false, false, false)]
    [InlineData("return complete(42, ['Done', 'Audit']);", false, false, false, true)]
    public async Task Published_registered_script_follows_the_selected_branches(string source, bool done, bool approved, bool audit, bool refused)
    {
        await using var host = await WorkbenchProcess.StartAsync(WorkbenchShell.Development);
        using var client = await SignInAsync(host);
        var script = new
        {
            nodeId = "script", activityVersionId = await ActivityVersionAsync(client, "Elsa.RunJavaScript"),
            inputs = new[] { Binding("script", "workflowState.setOutput('scriptValue', 'kept'); " + source), Binding("possibleOutcomes", new[] { "Approved", "Audit" }) },
            outputs = Array.Empty<object>()
        };
        var flowchartVersion = await ActivityVersionAsync(client, "Elsa.Flowchart");
        var definition = await SendAsync(client, HttpMethod.Post, "/design/workflows/definitions/submit", new
        {
            name = $"Registered script outcome {Guid.NewGuid():N}",
            state = new
            {
                variables = Array.Empty<object>(), inputs = Array.Empty<object>(),
                outputs = new[] { "done", "approved", "audit", "scriptValue" }.Select(key => new
                {
                    referenceKey = key, name = key, type = new { alias = "String", collectionKind = "single" }
                }),
                strategyOptions = new { persistenceMode = "Durable" },
                rootActivity = new
                {
                    nodeId = "root", activityVersionId = flowchartVersion, inputs = Array.Empty<object>(), outputs = Array.Empty<object>(),
                    structure = new
                    {
                        kind = "elsa.flowchart.structure", schemaVersion = "1.0.0",
                        payload = new
                        {
                            activities = new object[] { script, Record("done"), Record("approved"), Record("audit") },
                            startNodeId = "script",
                            connections = new[] { Edge("Audit", "audit"), Edge("Approved", "approved"), Edge("Done", "done") },
                            nodeMetadata = new { }, connectionMetadata = new { }
                        }
                    }
                }
            }
        });
        var publication = await SendAsync(client, HttpMethod.Post,
            $"/publishing/workflows/{(string)definition["version"]!["id"]!}/publish", new { });
        var start = await SendAsync(client, HttpMethod.Post, $"/runtime/workflows/executables/{(string)publication["artifactId"]!}/execute",
            new { sourceReferenceId = (string)publication["sourceReferenceId"]!, inputs = new { } });

        var run = await WaitForTerminalAsync(client, (string)start["workflowExecutionId"]!);

        Assert.Equal(refused ? "Faulted" : "Completed", (string?)run["instance"]?["status"]);
        Assert.Equal(refused ? null : "kept", (string?)run["outputs"]?["scriptValue"]?["value"]);
        if (refused)
            Assert.Equal("VF-ACT-006", (string?)run["instance"]?["subStatus"]);
        Assert.Equal(done ? "seen" : null, (string?)run["outputs"]?["done"]?["value"]);
        Assert.Equal(approved ? "seen" : null, (string?)run["outputs"]?["approved"]?["value"]);
        Assert.Equal(audit ? "seen" : null, (string?)run["outputs"]?["audit"]?["value"]);

        static object Record(string id) => new
        {
            nodeId = id, activityVersionId = "elsa.intrinsic.set-output@1",
            intrinsic = new { kind = "setOutput", valueType = new { alias = "String", collectionKind = "single" } },
            inputs = new[] { Binding("name", id), Binding("value", "seen") },
            outputs = Array.Empty<object>()
        };

        static object Edge(string port, string to) =>
            new { id = $"edge-{to}", source = new { nodeId = "script", port }, target = new { nodeId = to } };
    }
}
