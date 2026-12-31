using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Xunit;

namespace Elsa.Workbench.Tests;

public sealed partial class WorkbenchRegisteredLeafTests
{
    [Fact]
    public async Task Published_registered_decision_keeps_its_frozen_version_after_restart()
    {
        const string decisionXml = """
            <definitions xmlns="https://www.omg.org/spec/DMN/20191111/MODEL/" id="definitions" name="Approval" namespace="urn:approval">
              <decision id="approval" name="Approval">
                <decisionTable id="table" hitPolicy="UNIQUE">
                  <input id="amount"><inputExpression id="expression" typeRef="number"><text>amount</text></inputExpression></input>
                  <output id="level" name="level" typeRef="string"/>
                  <rule id="rule"><inputEntry id="threshold"><text>&gt; 1000</text></inputEntry><outputEntry id="value"><text>"Original"</text></outputEntry></rule>
                </decisionTable>
              </decision>
            </definitions>
            """;
        const string name = "Frozen decision witness";
        const string input = "decisionInputs";
        const string output = "decisionResult";
        const string outputType = "Object";
        var typedInputs = new { amount = new { kind = "number", value = "9007199254740993" } };
        await using var host = await WorkbenchProcess.StartAsync(WorkbenchShell.Development);
        using var client = await SignInAsync(host);
        var asset = await SendAsync(client, HttpMethod.Post, "/decisions",
            new { operationId = Guid.NewGuid().ToString(), name, xml = decisionXml });
        var decisionPath = $"/decisions/{(string)asset["id"]!}";
        var frozen = await PublishDecisionAsync(client, decisionPath, asset);
        var direct = await SendAsync(client, HttpMethod.Post, $"{decisionPath}/evaluate",
            new { versionId = (string)frozen["id"]!, inputs = typedInputs });

        var decisionVersion = await ActivityVersionAsync(client, "Elsa.EvaluateDecision");
        var flowchartVersion = await ActivityVersionAsync(client, "Elsa.Flowchart");
        var decision = new
        {
            nodeId = "decision", activityVersionId = decisionVersion,
            inputs = new[]
            {
                Binding("Decision", $"{(string)asset["id"]!}@latest"),
                Binding("Inputs", new { memberKey = input }, "WorkflowRequest")
            },
            outputs = Array.Empty<object>()
        };
        var capture = new
        {
            nodeId = "capture", activityVersionId = "elsa.intrinsic.set-output@1",
            intrinsic = new { kind = "setOutput", valueType = new { alias = outputType, collectionKind = "single" } },
            inputs = new[] { Binding("name", output), Binding("value", new { producerNodeId = "decision", projectionKey = "$result" }, "ActivityResult") },
            outputs = Array.Empty<object>()
        };
        var definition = await SendAsync(client, HttpMethod.Post, "/design/workflows/definitions/submit", new
        {
            name,
            state = new
            {
                variables = Array.Empty<object>(),
                inputs = new[] { new { referenceKey = input, name = input, type = new { alias = "Object", collectionKind = "single" }, isNullable = false } },
                outputs = new[] { new { referenceKey = output, name = output, type = new { alias = outputType, collectionKind = "single" } } },
                strategyOptions = new { persistenceMode = "Durable" },
                rootActivity = new
                {
                    nodeId = "root", activityVersionId = flowchartVersion, inputs = Array.Empty<object>(), outputs = Array.Empty<object>(),
                    structure = new
                    {
                        kind = "elsa.flowchart.structure", schemaVersion = "1.0.0",
                        payload = new
                        {
                            activities = new object[] { decision, capture }, startNodeId = "decision",
                            connections = new[] { new { id = "selected", source = new { nodeId = "decision", port = "Done" }, target = new { nodeId = "capture" } } },
                            nodeMetadata = new { }, connectionMetadata = new { }
                        }
                    }
                }
            }
        });
        var publication = await SendAsync(client, HttpMethod.Post,
            $"/publishing/workflows/{(string)definition["version"]!["id"]!}/publish", new { });

        var current = await SendAsync(client, HttpMethod.Get, decisionPath);
        var changed = await SendAsync(client, HttpMethod.Put, decisionPath, new
        {
            operationId = Guid.NewGuid().ToString(), expectedRevision = (string)current["revision"]!, name,
            xml = decisionXml.Replace("Original", "Replacement", StringComparison.Ordinal)
        });
        var newer = await PublishDecisionAsync(client, decisionPath, changed);
        Assert.NotEqual((string?)frozen["contentHash"], (string?)newer["contentHash"]);

        await using var restarted = await host.CrashAndRestartAsync();
        using var restartedClient = await SignInAsync(restarted);
        var execute = $"/runtime/workflows/executables/{(string)publication["artifactId"]!}/execute";
        var sourceReferenceId = (string)publication["sourceReferenceId"]!;
        var start = await SendAsync(restartedClient, HttpMethod.Post, execute,
            new { sourceReferenceId, inputs = new Dictionary<string, object> { [input] = typedInputs } });
        var completed = await WaitForTerminalAsync(restartedClient, (string)start["workflowExecutionId"]!);
        Assert.Equal("Completed", (string?)completed["instance"]?["status"]);
        var value = completed["outputs"]?[output]?["value"];
        Assert.NotNull(value);
        Assert.Equal("Success", (string?)value["status"]);
        Assert.Equal("Original", (string?)value["result"]?["value"]);
        Assert.True(JsonNode.DeepEquals(direct["contentHash"], value["contentHash"]));
        Assert.True(JsonNode.DeepEquals(direct["trace"], value["trace"]));

        var invalid = await SendAsync(restartedClient, HttpMethod.Post, execute,
            new { sourceReferenceId, inputs = new Dictionary<string, object> { [input] = new { amount = new { kind = "number", value = "1200", extra = true } } } });
        var refused = await WaitForTerminalAsync(restartedClient, (string)invalid["workflowExecutionId"]!);
        Assert.Equal("Faulted", (string?)refused["instance"]?["status"]);
        Assert.Equal("decisions.inputs-invalid", (string?)refused["instance"]?["subStatus"]);
    }

    private static object Binding(string referenceKey, object value, string expressionType = "Literal") =>
        new { referenceKey, value = new { expressionType, value } };

    private static Task<JsonNode> PublishDecisionAsync(HttpClient client, string path, JsonNode draft) =>
        SendAsync(client, HttpMethod.Post, $"{path}/publish", new
        {
            operationId = Guid.NewGuid().ToString(), expectedRevision = (string)draft["revision"]!
        });

    private static async Task<string> ActivityVersionAsync(HttpClient client, string key)
    {
        var catalogue = await SendAsync(client, HttpMethod.Get, $"/design/activities/definitions?search={Uri.EscapeDataString(key)}");
        var item = Assert.Single(catalogue["items"]!.AsArray(), entry => (string?)entry?["definition"]?["activityTypeKey"] == key);
        return (string)item!["definition"]!["headVersionId"]!;
    }

    private static async Task<JsonNode> WaitForTerminalAsync(HttpClient client, string runId)
    {
        var timeout = Stopwatch.StartNew();
        do
        {
            using var response = await client.GetAsync($"/runtime/workflows/instances/{runId}");
            if (response.StatusCode != HttpStatusCode.NotFound)
            {
                var run = await ReadAsync(response);
                if ((string?)run["instance"]?["status"] is "Completed" or "Faulted" or "Cancelled")
                    return run;
            }

            await Task.Delay(250);
        } while (timeout.Elapsed < TimeSpan.FromSeconds(30));

        throw new TimeoutException($"Run '{runId}' did not reach a terminal state.");
    }

    private static async Task<HttpClient> SignInAsync(WorkbenchProcess host)
    {
        var client = new HttpClient(new HttpClientHandler { UseCookies = true }) { BaseAddress = host.Client.BaseAddress };
        using var response = await client.PostAsJsonAsync("/_elsa/identity/login", new { username = "admin", password = "Password123!" });
        if (response.IsSuccessStatusCode)
            return client;

        client.Dispose();
        throw new InvalidOperationException($"Workbench sign-in returned {response.StatusCode}.");
    }

    private static async Task<JsonNode> SendAsync(HttpClient client, HttpMethod method, string path, object? body = null)
    {
        using var request = new HttpRequestMessage(method, path);
        if (body is not null)
            request.Content = JsonContent.Create(body);
        using var response = await client.SendAsync(request);
        return await ReadAsync(response);
    }

    private static async Task<JsonNode> ReadAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, $"{response.RequestMessage?.Method} {response.RequestMessage?.RequestUri}: {response.StatusCode} {body}");
        return JsonNode.Parse(body)!;
    }
}
