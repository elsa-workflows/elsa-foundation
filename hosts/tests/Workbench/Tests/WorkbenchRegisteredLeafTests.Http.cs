using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using Xunit;

namespace Elsa.Workbench.Tests;

public sealed partial class WorkbenchRegisteredLeafTests
{
    [Fact]
    public async Task Published_registered_http_job_commits_response_with_guarded_connection()
    {
        const string connection = "registered-http-witness";
        const string credential = "synthetic-registered-http-key";
        using var receiver = StartReceiver(out var address);
        await using var host = await WorkbenchProcess.StartAsync(WorkbenchShell.Development);
        using var client = await SignInAsync(host);
        await SendAsync(client, HttpMethod.Post, "/connections", new
        {
            name = connection, typeName = "http", authScheme = "api-key",
            settings = new { allowedHosts = "127.0.0.1", allowInsecureHttp = "true", placement = "header", headerName = "X-Api-Key" },
            secretFields = new { apiKey = new { sourceKind = "secret", value = credential } }
        });

        var observation = RespondOnceAsync();
        var runId = await StartHttpAsync(client, "201", [
            Binding("Url", address),
            Binding("Method", "POST"),
            Binding("Content", "café"),
            Binding("ContentType", "text/plain; charset=iso-8859-1"),
            Binding("ExpectedStatusCodes", new[] { 201 }),
            Binding("Connection", new { connection, type = "http" }, "Connection")
        ]);
        var received = await observation;
        Assert.Equal("POST", received.Method);
        Assert.Equal(credential, received.Key);
        Assert.False(string.IsNullOrWhiteSpace(received.EffectKey));
        Assert.Equal("café", received.Body);

        var completed = await WaitForTerminalAsync(client, runId);
        Assert.Equal("Completed", (string?)completed["instance"]?["status"]);
        AssertResponse(completed);

        await using var restarted = await host.CrashAndRestartAsync();
        using var restartedClient = await SignInAsync(restarted);
        var retained = await SendAsync(restartedClient, HttpMethod.Get, $"/runtime/workflows/instances/{runId}");
        AssertResponse(retained);

        void AssertResponse(JsonNode run)
        {
            var value = run["outputs"]?["httpResponse"]?["value"];
            Assert.NotNull(value);
            Assert.Equal(201, (int?)value["statusCode"]);
            Assert.StartsWith("café ", (string?)value["responseBody"]);
            Assert.Equal("preserved", (string?)value["responseHeaders"]?["X-Witness"]?[0]);
            Assert.DoesNotContain("set-cookie", value["responseHeaders"]!.AsObject().Select(h => h.Key.ToLowerInvariant()));
            Assert.DoesNotContain(credential, run.ToJsonString());
        }

        async Task<(string Method, string? Key, string? EffectKey, string Body)> RespondOnceAsync()
        {
            var context = await receiver.GetContextAsync().WaitAsync(TimeSpan.FromSeconds(30));
            using var request = new StreamReader(context.Request.InputStream, Encoding.Latin1);
            var body = await request.ReadToEndAsync();
            var response = context.Response;
            response.StatusCode = 201;
            response.ContentType = "text/plain; charset=iso-8859-1";
            response.Headers.Add("X-Witness", "preserved");
            response.Headers.Add("Set-Cookie", "fixture=discard");
            var bytes = Encoding.Latin1.GetBytes($"café {credential}");
            response.ContentLength64 = bytes.Length;
            await response.OutputStream.WriteAsync(bytes);
            response.Close();
            return (context.Request.HttpMethod, context.Request.Headers["X-Api-Key"],
                context.Request.Headers["Idempotency-Key"], body);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Published_registered_http_supports_timeout_and_cancellation(bool cancel)
    {
        using var receiver = StartReceiver(out var address);
        await using var host = await WorkbenchProcess.StartAsync(WorkbenchShell.Development);
        using var client = await SignInAsync(host);
        var accepted = receiver.GetContextAsync();
        var timeout = cancel ? "00:00:30" : "00:00:02";
        var runId = await StartHttpAsync(client, "Timeout", [Binding("Url", address), Binding("Timeout", timeout)]);
        var request = await accepted.WaitAsync(TimeSpan.FromSeconds(20));
        try
        {
            Assert.Equal("GET", request.Request.HttpMethod);
            if (cancel)
                await SendAsync(client, HttpMethod.Post, $"/runtime/workflows/instances/{runId}/cancel", new { });
            var completed = await WaitForTerminalAsync(client, runId);
            Assert.Equal(cancel ? "Cancelled" : "Completed", (string?)completed["instance"]?["status"]);
            if (cancel)
            {
                Assert.Null(completed["outputs"]?["httpResponse"]);
                return;
            }

            var captured = completed["outputs"]?["httpResponse"]?.AsObject();
            Assert.NotNull(captured);
            Assert.True(captured.ContainsKey("value"));
            // The persisted job deadline can win before the transport reports its own timeout.
            if (captured["value"] is JsonObject value)
            {
                foreach (var member in new[] { "statusCode", "responseBody", "responseHeaders" })
                {
                    Assert.True(value.ContainsKey(member));
                    Assert.Null(value[member]);
                }
            }
            else Assert.Null(captured["value"]);
        }
        finally
        {
            request.Response.Abort();
        }
    }

    [Fact]
    public async Task Published_registered_http_accepts_the_longest_timeout()
    {
        using var receiver = StartReceiver(out var address);
        await using var host = await WorkbenchProcess.StartAsync(WorkbenchShell.Development);
        using var client = await SignInAsync(host);
        var accepted = receiver.GetContextAsync();
        var runId = await StartHttpAsync(client, "Done", [Binding("Url", address), Binding("Timeout", "1.00:00:00")]);
        (await accepted.WaitAsync(TimeSpan.FromSeconds(20))).Response.Close();

        var result = await WaitForTerminalAsync(client, runId);
        Assert.Equal("Completed", (string?)result["instance"]?["status"]);
        Assert.Equal(200, (int?)result["outputs"]?["httpResponse"]?["value"]?["statusCode"]);
    }

    [Theory]
    [InlineData("1.00:00:00.001")]
    [InlineData("00:00:00")]
    public async Task A_timeout_out_of_bounds_cannot_be_published(string timeout)
    {
        await using var host = await WorkbenchProcess.StartAsync(WorkbenchShell.Development);
        using var client = await SignInAsync(host);
        var versionId = await SubmitHttpAsync(client, "Done", [Binding("Url", "http://127.0.0.1/"), Binding("Timeout", timeout)]);

        using var response = await client.PostAsJsonAsync($"/publishing/workflows/{versionId}/publish", new { });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var refusal = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
        Assert.Equal("VF-COER-001", (string?)refusal["errorCode"]);
        Assert.Equal("Timeout", (string?)refusal["diagnostics"]?[0]?["location"]?["referenceKey"]);
    }

    private static async Task<string> StartHttpAsync(HttpClient client, string outcome, object[] inputs)
    {
        var versionId = await SubmitHttpAsync(client, outcome, inputs);
        var publication = await SendAsync(client, HttpMethod.Post, $"/publishing/workflows/{versionId}/publish", new { });
        var start = await SendAsync(client, HttpMethod.Post, $"/runtime/workflows/executables/{(string)publication["artifactId"]!}/execute",
            new { sourceReferenceId = (string)publication["sourceReferenceId"]!, inputs = new { } });
        return (string)start["workflowExecutionId"]!;
    }

    private static async Task<string> SubmitHttpAsync(HttpClient client, string outcome, object[] inputs)
    {
        const string output = "httpResponse";
        var http = new
        {
            nodeId = "http", activityVersionId = await ActivityVersionAsync(client, "Elsa.SendHttpRequest"),
            inputs, outputs = Array.Empty<object>()
        };
        var capture = new
        {
            nodeId = "capture", activityVersionId = "elsa.intrinsic.set-output@1",
            intrinsic = new { kind = "setOutput", valueType = new { alias = "Object", collectionKind = "single" } },
            inputs = new[] { Binding("name", output), Binding("value", new { producerNodeId = "http", projectionKey = "$result" }, "ActivityResult") },
            outputs = Array.Empty<object>()
        };
        var definition = await SendAsync(client, HttpMethod.Post, "/design/workflows/definitions/submit", new
        {
            name = $"Registered HTTP {outcome} witness",
            state = new
            {
                variables = Array.Empty<object>(), inputs = Array.Empty<object>(),
                outputs = new[] { new { referenceKey = output, name = output, type = new { alias = "Object", collectionKind = "single" } } },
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
                            activities = new object[] { http, capture }, startNodeId = "http",
                            connections = new[] { new { id = "selected", source = new { nodeId = "http", port = outcome }, target = new { nodeId = "capture" } } },
                            nodeMetadata = new { }, connectionMetadata = new { }
                        }
                    }
                }
            }
        });
        return (string)definition["version"]!["id"]!;
    }

    private static HttpListener StartReceiver(out string address)
    {
        using var reservation = new TcpListener(IPAddress.Loopback, 0);
        reservation.Start();
        address = $"http://127.0.0.1:{((IPEndPoint)reservation.LocalEndpoint).Port}/";
        reservation.Stop();

        var listener = new HttpListener();
        listener.Prefixes.Add(address);
        listener.Start();
        return listener;
    }
}
