using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;

namespace Elsa.Workbench.Tests;

public sealed class WorkbenchSelectedOutcomesTests
{
    [Fact]
    public async Task Switch_records_every_selected_name_in_case_order_across_a_stock_Workbench_restart()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var token = deadline.Token;
        await using var host = await WorkbenchProcess.StartAsync(WorkbenchShell.Development);
        using var client = new HttpClient(new HttpClientHandler { UseCookies = true }) { BaseAddress = host.Client.BaseAddress };
        await SignInAsync(client, token);

        var sequence = await VersionAsync(client, "Elsa.Sequence", token);
        var @switch = await VersionAsync(client, "Elsa.Switch", token);
        var line = await VersionAsync(client, "Elsa.WriteLine", token);
        var endpoint = await VersionAsync(client, "Elsa.HttpEndpoint", token);
        var cases = new[]
        {
            new { caseId = "notify", match = "Notify", condition = Literal("condition", true), activity = (object?)null },
            new { caseId = "audit", match = "Audit", condition = Literal("condition", false), activity = Node("audit-body", line, [Literal("text", "never runs")]) },
            new { caseId = "approved", match = "Approved", condition = Literal("condition", true), activity = Node("approved-body", line, [Literal("text", "runs once")]) }
        };
        var match = Node("match", @switch, [], new
        {
            kind = "elsa.switch.structure",
            schemaVersion = "2.0.0",
            payload = new { cases, mode = "MatchAny" }
        });
        var wait = Node("wait", endpoint,
            [Literal("Path", "/selected-outcomes/release"), Literal("CanStartWorkflow", false), Literal("SupportedMethods", new[] { "POST" })]);
        var rootActivity = Node("sequence", sequence, [], new
        {
            kind = "elsa.sequence.structure",
            schemaVersion = "1.0.0",
            payload = new { activities = new[] { match, wait } }
        });
        var submitted = await PostAsync(client, "/design/workflows/definitions/submit",
            new { name = "Selected outcomes", state = new { inputs = Array.Empty<object>(), outputs = Array.Empty<object>(), variables = Array.Empty<object>(), rootActivity } }, token);
        var published = await PostAsync(client, $"/publishing/workflows/{(string)submitted["version"]!["id"]!}/publish", new { }, token);
        var started = await PostAsync(client, $"/runtime/workflows/executables/{(string)published["artifactId"]!}/execute",
            new { sourceReferenceId = (string)published["sourceReferenceId"]! }, token);
        var run = $"/runtime/workflows/instances/{(string)started["workflowExecutionId"]!}";
        var activities = run + "/activity-executions";
        var expected = new[] { "Notify", "Approved" };

        while (true)
        {
            using var response = await client.GetAsync(run, token);
            if (response.StatusCode != HttpStatusCode.NotFound)
            {
                response.EnsureSuccessStatusCode();
                var instance = await response.Content.ReadFromJsonAsync<JsonNode>(token);
                Assert.Equal("Running", (string?)instance?["instance"]?["status"]);
                var page = await client.GetFromJsonAsync<JsonNode>(activities, token);
                if (page!["items"]!.AsArray().Any(item => (string?)item?["execution"]?["authoredActivityId"] == "wait"))
                    break;
            }
            await Task.Delay(100, token);
        }
        var execution = await AssertInspectionAsync(client);

        await using var reopened = await host.CrashAndRestartAsync();
        using var reopenedClient = new HttpClient(new HttpClientHandler { UseCookies = true }) { BaseAddress = reopened.Client.BaseAddress };
        await SignInAsync(reopenedClient, token);
        Assert.Equal(execution, await AssertInspectionAsync(reopenedClient));
        using var release = await reopenedClient.PostAsync("/workflows/http/selected-outcomes/release", null, token);
        release.EnsureSuccessStatusCode();
        while (true)
        {
            var instance = await reopenedClient.GetFromJsonAsync<JsonNode>(run, token);
            var status = (string?)instance?["instance"]?["status"];
            if (status == "Completed") break;
            Assert.Equal("Running", status);
            await Task.Delay(100, token);
        }
        Assert.Equal(execution, await AssertInspectionAsync(reopenedClient));

        async Task<string> AssertInspectionAsync(HttpClient session)
        {
            var page = await session.GetFromJsonAsync<JsonNode>(activities, token);
            var rows = page!["items"]!.AsArray().Select(item => item!["execution"]!).ToArray();
            Assert.Single(rows, row => (string?)row["authoredActivityId"] == "approved-body");
            Assert.DoesNotContain(rows, row => (string?)row["authoredActivityId"] == "audit-body");
            var matched = Assert.Single(rows, row => (string?)row["authoredActivityId"] == "match");
            Assert.Equal("Completed", (string?)matched["status"]);
            Assert.Equal(expected, matched["outcomeNames"]!.AsArray().Select(item => (string)item!));
            var id = (string)matched["activityExecutionId"]!;
            Assert.Single(rows, row => (string?)row["provenance"]?["parentActivityExecutionId"] == id);
            var detail = await session.GetFromJsonAsync<JsonNode>($"{activities}/{Uri.EscapeDataString(id)}", token);
            Assert.Equal(expected, detail!["outcomeNames"]!.AsArray().Select(item => (string)item!));
            var history = await session.GetFromJsonAsync<JsonNode>($"{run}/history?name=ActivityCompleted&limit=100", token);
            var committed = Assert.Single(history!["items"]!.AsArray(), item => (string?)item?["activityExecutionId"] == id);
            Assert.Equal(expected, JsonSerializer.Deserialize<string[]>((string)committed!["metadata"]!["history.outcomeNames"]!));
            return id;
        }
    }

    [Fact]
    public async Task An_explicitly_empty_script_selection_has_no_outcomes_or_Done_successor()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var token = deadline.Token;
        await using var host = await WorkbenchProcess.StartAsync(WorkbenchShell.Development);
        using var client = new HttpClient(new HttpClientHandler { UseCookies = true }) { BaseAddress = host.Client.BaseAddress };
        await SignInAsync(client, token);

        var script = Node("choose-nothing", await VersionAsync(client, "Elsa.RunJavaScript", token),
            [Literal("script", "return complete(null, []);")]);
        var successor = Node("done-branch", await VersionAsync(client, "Elsa.WriteLine", token),
            [Literal("text", "This branch requires Done.")]);
        var rootActivity = Node("flowchart", await VersionAsync(client, "Elsa.Flowchart", token), [], new
        {
            kind = "elsa.flowchart.structure",
            schemaVersion = "1.0.0",
            payload = new
            {
                startNodeId = "choose-nothing",
                activities = new[] { script, successor },
                connections = new[] { new { id = "done", source = new { nodeId = "choose-nothing", port = "Done" }, target = new { nodeId = "done-branch" } } },
                nodeMetadata = new { }, connectionMetadata = new { }
            }
        });
        var submitted = await PostAsync(client, "/design/workflows/definitions/submit",
            new { name = "Explicit empty outcome", state = new { inputs = Array.Empty<object>(), outputs = Array.Empty<object>(), variables = Array.Empty<object>(), rootActivity } }, token);
        var published = await PostAsync(client, $"/publishing/workflows/{(string)submitted["version"]!["id"]!}/publish", new { }, token);
        var started = await PostAsync(client, $"/runtime/workflows/executables/{(string)published["artifactId"]!}/execute",
            new { sourceReferenceId = (string)published["sourceReferenceId"]! }, token);
        var run = $"/runtime/workflows/instances/{(string)started["workflowExecutionId"]!}";
        while (true)
        {
            using var response = await client.GetAsync(run, token);
            if (response.StatusCode != HttpStatusCode.NotFound)
            {
                response.EnsureSuccessStatusCode();
                var instance = await response.Content.ReadFromJsonAsync<JsonNode>(token);
                var status = (string?)instance?["instance"]?["status"];
                if (status == "Completed") break;
                Assert.Equal("Running", status);
            }
            await Task.Delay(100, token);
        }

        var activities = run + "/activity-executions";
        var page = await client.GetFromJsonAsync<JsonNode>(activities, token);
        var rows = page!["items"]!.AsArray().Select(item => item!["execution"]!).ToArray();
        Assert.DoesNotContain(rows, row => (string?)row["authoredActivityId"] == "done-branch");
        var chosen = Assert.Single(rows, row => (string?)row["authoredActivityId"] == "choose-nothing");
        Assert.Equal("Completed", (string?)chosen["status"]);
        Assert.Empty(chosen["outcomeNames"]!.AsArray());
        var id = (string)chosen["activityExecutionId"]!;
        var detail = await client.GetFromJsonAsync<JsonNode>($"{activities}/{Uri.EscapeDataString(id)}", token);
        Assert.Equal(id, (string?)detail!["activityExecutionId"]);
        Assert.Empty(detail["outcomeNames"]!.AsArray());
        var history = await client.GetFromJsonAsync<JsonNode>($"{run}/history?name=ActivityCompleted&limit=100", token);
        var committed = Assert.Single(history!["items"]!.AsArray(), item => (string?)item?["activityExecutionId"] == id);
        Assert.Equal("[]", (string?)committed!["metadata"]!["history.outcomeNames"]);
    }

    private static async Task<string> VersionAsync(HttpClient client, string type, CancellationToken token)
    {
        var page = await client.GetFromJsonAsync<JsonNode>($"/design/activities/definitions?search={Uri.EscapeDataString(type)}", token);
        var activity = Assert.Single(page!["items"]!.AsArray(), item => (string?)item?["definition"]?["activityTypeKey"] == type);
        return (string)activity!["definition"]!["headVersionId"]!;
    }

    private static object Node(string nodeId, string activityVersionId, object[] inputs, object? structure = null) =>
        new { nodeId, activityVersionId, inputs, outputs = Array.Empty<object>(), structure };

    private static object Literal(string referenceKey, object value) =>
        new { referenceKey, value = new { expressionType = "Literal", value } };

    private static async Task SignInAsync(HttpClient client, CancellationToken token)
    {
        using var response = await client.PostAsJsonAsync("/_elsa/identity/login", new { username = "admin", password = "Password123!" }, token);
        response.EnsureSuccessStatusCode();
    }

    private static async Task<JsonNode> PostAsync(HttpClient client, string path, object payload, CancellationToken token)
    {
        using var response = await client.PostAsJsonAsync(path, payload, token);
        var body = await response.Content.ReadAsStringAsync(token);
        Assert.True(response.IsSuccessStatusCode, $"POST {path} returned {(int)response.StatusCode}: {body}");
        return JsonNode.Parse(body)!;
    }
}
