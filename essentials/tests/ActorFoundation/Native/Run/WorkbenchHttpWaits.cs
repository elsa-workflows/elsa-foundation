using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Elsa.Workflows.Runtime.KernelHost.TestSupport;

namespace Elsa.Workbench.Qualification;

internal static partial class WorkbenchChecks
{
    internal static async Task RunHttpWaitsAsync(string executable, bool postgres)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var token = deadline.Token;
        var workspace = Directory.CreateTempSubdirectory("elsa-workbench-http-waits-");
        var sqlite = postgres ? null : Path.Combine(workspace.FullName, "kernel.sqlite");
        try
        {
            using var host = WorkbenchProcess.Start(executable, workspace, sqlite);
            using var client = await OpenClientAsync(host);
            var stockExecution = await CheckStockExecutionAsync();
            var waitsToResumeAfterRestart = new List<(string Kind, string Order, string Run, string ActivityExecution)>();

            foreach (var (kind, flowchart) in new[] { ("native", false), ("chart", true) })
            {
                var path = $"{kind}/orders/{{Id}}";
                var start = await EndpointAsync("start", path + "/ship", starts: true);
                var accepted = await NodeAsync("accepted", "Elsa.WriteHttpResponse",
                    ("StatusCode", Literal(202)), ("Body", BodyFrom("start")));
                var wait = await EndpointAsync("wait", path + "/cancel", starts: false, RouteData("start"));
                var cancelled = await NodeAsync("cancelled", "Elsa.WriteHttpResponse",
                    ("Body", BodyFrom("wait")));
                var publication = await PublishAsync($"HTTP wait {kind}", [start, accepted, wait, cancelled], flowchart);
                Require(publication.Ok, $"{kind}: the normal publication route accepts the authored HTTP wait ({publication.Body}).");

                const string a = "A/b%41";
                const string b = "a/b%41";
                using (var missing = await PostAsync(client, kind, a, "cancel"))
                    Require(missing.StatusCode == HttpStatusCode.NotFound, $"{kind}: the published cancel route returns 404 before a run waits.");
                var first = await StartAsync(kind, a);
                var second = await StartAsync(kind, b);
                await ExpectStateAsync(client, first, "Running");
                await ExpectStateAsync(client, second, "Running");
                using (var wrong = await PostAsync(client, kind, "A/B%41", "cancel"))
                    Require(wrong.StatusCode == HttpStatusCode.NotFound, $"{kind}: a case-mismatched correlation value reaches no run.");
                await ResumeAsync(client, kind, b);
                await ExpectStateAsync(client, first, "Running");
                await ExpectStateAsync(client, second, "Completed");
                waitsToResumeAfterRestart.Add((kind, a, first, await FindPendingWaitAsync(client, first)));
            }

            var clashes = await EndpointAsync("start", "chart/orders/{Other}/cancel", starts: true);
            var conflict = await PublishAsync("Start conflicting with a published wait", [clashes], flowchart: false);
            Require(!conflict.Ok && conflict.Body.Contains("are a start and a wait", StringComparison.Ordinal),
                "publication refuses a start claiming the HTTP method and template shape of a served wait");

            var originalProcess = host.Id;
            await host.StopAsync();
            using var restarted = WorkbenchProcess.Start(executable, workspace, sqlite);
            using var session = await OpenClientAsync(restarted);
            Require(restarted.Id != originalProcess, $"Workbench restarted in a new process ({originalProcess} to {restarted.Id}).");

            foreach (var (kind, order, run, pendingActivity) in waitsToResumeAfterRestart)
            {
                Require(await FindPendingWaitAsync(session, run) == pendingActivity,
                    $"{kind}: Workbench recovered the original pending activity {pendingActivity} on {run}.");
                await ResumeAsync(session, kind, order);
                await ExpectCompletedRunAsync(session, run, "PublishedRun");
                var terminalActivity = await ReadCompletedWaitAsync(session, run, pendingActivity);
                using var replay = await PostAsync(session, kind, order, "cancel");
                Require(replay.StatusCode == HttpStatusCode.NotFound,
                    $"{kind}: replay cannot consume the completed wait on {run} (HTTP {(int)replay.StatusCode}).");
                await ExpectStateAsync(session, run, "Completed");
                Require(await ReadCompletedWaitAsync(session, run, pendingActivity) == terminalActivity,
                    $"{kind}: {run} retains exactly one wait completion and one terminal activity after replay.");
            }

            if (sqlite is not null)
                await CheckStockSqliteRestartAsync(session, stockExecution, sqlite);
            await restarted.StopAsync();
            if (sqlite is null)
                await WorkbenchProcess.CheckPostgresStoresAsync(stockExecution.PublishedActor, stockExecution.TestActor, token);

            async Task<string> FindPendingWaitAsync(HttpClient session, string run)
            {
                await ExpectStateAsync(session, run, "Running");
                while (true)
                {
                    var activities = await ReadActivitiesAsync(session, run);
                    Require(activities.All(activity => !IsAuthoredActivity(activity, "cancelled")),
                        $"{run} has no activity after the pending HTTP wait.");
                    var wait = activities.SingleOrDefault(activity => IsAuthoredActivity(activity, "wait"));
                    if (wait.ValueKind != JsonValueKind.Undefined &&
                        wait.GetProperty("status").GetString() is "Running" or "Waiting")
                        return wait.GetProperty("activityExecutionId").GetString()!;
                    await Task.Delay(100, token);
                }
            }

            async Task<string> ReadCompletedWaitAsync(HttpClient session, string run, string pendingActivity)
            {
                var activities = await ReadActivitiesAsync(session, run);
                var wait = activities.Single(activity => IsAuthoredActivity(activity, "wait"));
                var terminal = activities.Single(activity => IsAuthoredActivity(activity, "cancelled"));
                Require(wait.GetProperty("activityExecutionId").GetString() == pendingActivity &&
                    wait.GetProperty("status").GetString() == "Completed" &&
                    terminal.GetProperty("status").GetString() == "Completed",
                    $"{run} completed the original wait and exactly one following activity.");
                var terminalActivity = terminal.GetProperty("activityExecutionId").GetString()!;
                var historyRoute = $"/runtime/workflows/instances/{Uri.EscapeDataString(run)}/history?limit=100";
                var history = await ReadAsync(historyRoute, session: session);
                Require(history.GetProperty("scopeComplete").GetBoolean() &&
                    history.GetProperty("coverage").GetProperty("purgedThroughSequence").GetInt64() == 0 &&
                    history.GetProperty("scannedThroughSequence").GetInt64() == history.GetProperty("upperSequence").GetInt64(),
                    $"The history page covers all committed activity events for {run}.");

                // The activity timeline collapses repeat completions for the same execution ID.
                var completions = history.GetProperty("items").EnumerateArray()
                    .Where(item => item.GetProperty("name").GetString() == "ActivityCompleted")
                    .Select(item => item.GetProperty("activityExecutionId").GetString())
                    .Where(id => id == pendingActivity || id == terminalActivity);
                Require(completions.SequenceEqual([pendingActivity, terminalActivity]),
                    $"{run} committed exactly one completion for the original wait and one for the following activity.");
                return terminalActivity;
            }

            async Task<JsonElement[]> ReadActivitiesAsync(HttpClient session, string run)
            {
                var route = $"/runtime/workflows/instances/{Uri.EscapeDataString(run)}/activity-executions?limit=20";
                var page = await ReadAsync(route, session: session);
                var activities = page.GetProperty("items").EnumerateArray().Select(row => row.GetProperty("execution")).ToArray();
                Require(page.GetProperty("totalCount").GetInt64() == activities.Length &&
                    activities.All(activity => activity.GetProperty("workflowExecutionId").GetString() == run),
                    $"{run} has a complete activity timeline for this exact instance.");
                return activities;
            }

            static bool IsAuthoredActivity(JsonElement activity, string id) =>
                activity.GetProperty("authoredActivityId").GetString() == id;

            async Task<HttpClient> OpenClientAsync(WorkbenchProcess process)
            {
                await process.WaitReadyAsync(token);
                var address = new Uri(await process.ListeningAsync(token));
                Require(address.IsLoopback && address.Port != 5095, "the Workbench uses a dedicated loopback listener");
                var session = new HttpClient(new HttpClientHandler { CookieContainer = new(), AllowAutoRedirect = false }) { BaseAddress = address };
                try
                {
                    await WaitForStockShellAsync(session);
                    using var login = await session.PostAsJsonAsync("/_elsa/identity/login", new { username = "admin", password = "Password123!" }, token);
                    Require(login.IsSuccessStatusCode, "the administrator signs in through the normal identity route");
                    return session;
                }
                catch { session.Dispose(); throw; }
            }

            async Task WaitForStockShellAsync(HttpClient session)
            {
                while (true)
                {
                    using var response = await session.GetAsync("/health/ready", token);
                    if (response.IsSuccessStatusCode) return;
                    var body = await response.Content.ReadAsStringAsync(token);
                    Require(response.StatusCode == HttpStatusCode.ServiceUnavailable && !body.Contains("shell_activation_failed", StringComparison.Ordinal),
                        $"the stock Workbench shell becomes ready ({(int)response.StatusCode}: {body}).");
                    await Task.Delay(100, token);
                }
            }

            async Task<StockWorkflowExecution> CheckStockExecutionAsync()
            {
                _ = await ReadAsync("/runtime/workflows/retention");
                Console.WriteLine("ok the configured Actor owner answers the standard retention endpoint");
                using var oldReads = await client.GetAsync("/runtime/core-preview/workflows/instances", token);
                Require(oldReads.StatusCode == HttpStatusCode.NotFound, "the stock Workbench does not map the preview read edge.");

                var body = await NodeAsync("write", "Elsa.WriteLine", ("text", Literal("stock-workbench-execution")));
                var published = await PublishAsync("Stock Workbench execution", [body], flowchart: false);
                if (!published.Ok)
                    throw new InvalidOperationException($"The stock Workbench refused the authored Sequence: {published.Body}");
                using var receipt = JsonDocument.Parse(published.Body);
                var artifact = receipt.RootElement.GetProperty("artifactId").GetString()!;
                var sourceReferenceId = receipt.RootElement.GetProperty("sourceReferenceId").GetString()!;
                var execution = await ExecuteAsync(client, artifact, sourceReferenceId);
                var testRun = await ReadAsync($"/publishing/workflows/{published.Version}/test-runs",
                    new { acknowledgeUnavailableExpressionValidation = true });
                var testActor = testRun.GetProperty("workflowExecutionId").GetString()!;
                Require(execution != testActor, "published Execute and saved TestRun admit separate runs");
                await ExpectCompletedRunAsync(client, execution, "PublishedRun");
                await ExpectCompletedRunAsync(client, testActor, "TestRun");
                return new(execution, testActor, artifact, sourceReferenceId);
            }

            async Task CheckStockSqliteRestartAsync(HttpClient session, StockWorkflowExecution execution, string path)
            {
                Require(File.Exists(path), "the stock SQLite owner persisted execution in its configured file.");
                var route = $"/runtime/workflows/instances/{Uri.EscapeDataString(execution.PublishedActor)}";
                var old = await ReadAsync(route, session: session);
                var instance = old.GetProperty("instance");
                Require(instance.GetProperty("workflowExecutionId").GetString() == execution.PublishedActor &&
                    instance.GetProperty("status").GetString() == "Completed" &&
                    instance.GetProperty("artifactId").GetString() == execution.ArtifactId &&
                    instance.GetProperty("sourceReferenceId").GetString() == execution.SourceReferenceId,
                    "stock SQLite restarts on the same file and reads the completed Actor with its exact publication.");
                await RequireActivityTimelineAsync(session, route, execution.PublishedActor, token);
                var rerun = await ExecuteAsync(session, execution.ArtifactId, execution.SourceReferenceId);
                Require(rerun != execution.PublishedActor, "stock SQLite serves the restored publication after restart.");
                await ExpectCompletedRunAsync(session, rerun, "PublishedRun");
            }

            async Task<string> ExecuteAsync(HttpClient session, string artifact, string sourceReferenceId)
            {
                var receipt = await ReadAsync($"/runtime/workflows/executables/{Uri.EscapeDataString(artifact)}/execute", new { sourceReferenceId }, session);
                return receipt.GetProperty("workflowExecutionId").GetString()!;
            }

            async Task ExpectCompletedRunAsync(HttpClient session, string actor, string kind)
            {
                while (true)
                {
                    using var response = await session.GetAsync($"/runtime/workflows/instances/{Uri.EscapeDataString(actor)}", token);
                    if (response.StatusCode != HttpStatusCode.NotFound)
                    {
                        var body = await response.Content.ReadAsStringAsync(token);
                        if (!response.IsSuccessStatusCode)
                            throw new InvalidOperationException($"The stock {kind} details answered {(int)response.StatusCode}: {body}");
                        using var detail = JsonDocument.Parse(body);
                        var instance = detail.RootElement.GetProperty("instance");
                        var status = instance.GetProperty("status").GetString();
                        Require(instance.GetProperty("workflowExecutionId").GetString() == actor && instance.GetProperty("runKind").GetString() == kind,
                            $"the standard details show the exact admitted stock {kind}.");
                        if (status == "Completed") return;
                        Require(status == "Running", $"the stock {kind} completes (current status {status}).");
                    }
                    await Task.Delay(100, token);
                }
            }

            Task<HttpResponseMessage> PostAsync(HttpClient session, string kind, string order, string action) =>
                session.PostAsync($"/workflows/http/{kind}/orders/{Uri.EscapeDataString(order)}/{action}", null, token);

            async Task<string> StartAsync(string kind, string order)
            {
                using var reply = await PostAsync(client, kind, order, "ship");
                Require(reply.StatusCode == HttpStatusCode.Accepted && await reply.Content.ReadAsStringAsync(token) == order,
                    $"{kind}: the authored start returns 202 and sees the exact decoded route value.");
                return reply.Headers.GetValues("X-Elsa-Workflow-Instance-Id").Single();
            }

            async Task ResumeAsync(HttpClient session, string kind, string order)
            {
                using var reply = await PostAsync(session, kind, order, "cancel");
                Require(reply.StatusCode == HttpStatusCode.OK && await reply.Content.ReadAsStringAsync(token) == order,
                    $"{kind}: the held resume sees the exact decoded value '{order}' (HTTP {(int)reply.StatusCode}).");
            }

            async Task ExpectStateAsync(HttpClient session, string run, string expected)
            {
                var details = await ReadAsync($"/runtime/workflows/instances/{Uri.EscapeDataString(run)}", session: session);
                var instance = details.GetProperty("instance");
                Require(instance.GetProperty("workflowExecutionId").GetString() == run &&
                    instance.GetProperty("status").GetString() == expected,
                    $"the exact admitted run {run} is {expected} in standard instance details");
            }

            Task<object> EndpointAsync(string id, string path, bool starts, object? values = null)
            {
                List<(string, object)> inputs = [("Path", Literal(path)), ("CanStartWorkflow", Literal(starts)),
                    ("SupportedMethods", Literal(new[] { "POST" }))];
                if (values is not null) inputs.Add(("RouteValues", values));
                return NodeAsync(id, "Elsa.HttpEndpoint", inputs.ToArray());
            }

            async Task<(bool Ok, string Body, string Version)> PublishAsync(string name, object[] activities, bool flowchart)
            {
                string type = flowchart ? "Elsa.Flowchart" : "Elsa.Sequence";
                string kind = flowchart ? "elsa.flowchart.structure" : "elsa.sequence.structure";
                object payload = flowchart
                    ? new { activities, startNodeId = "start", connections = activities.Length == 2
                        ? new[] { Edge("start", "accepted") }
                        : new[] { Edge("start", "accepted"), Edge("accepted", "wait"), Edge("wait", "cancelled") } }
                    : new { activities };
                var root = new { nodeId = "root", activityVersionId = await CatalogueVersionAsync(type), outputs = Array.Empty<object>(),
                    inputs = Array.Empty<object>(), structure = new { kind, schemaVersion = "1.0.0", payload } };
                var submitted = await ReadAsync("/design/workflows/definitions/submit", new
                {
                    name, state = new { rootActivity = root, variables = Array.Empty<object>(), inputs = Array.Empty<object>(), outputs = Array.Empty<object>() }
                });
                var version = submitted.GetProperty("version").GetProperty("id").GetString()!;
                using var reply = await client.PostAsJsonAsync($"/publishing/workflows/{Uri.EscapeDataString(version)}/publish", new { }, token);
                return (reply.IsSuccessStatusCode, await reply.Content.ReadAsStringAsync(token), version);
            }

            async Task<object> NodeAsync(string id, string type, params (string Key, object Value)[] bindings) => new
            {
                nodeId = id, activityVersionId = await CatalogueVersionAsync(type), outputs = Array.Empty<object>(),
                inputs = bindings.Select(binding => new { referenceKey = binding.Key, value = binding.Value })
            };

            async Task<string> CatalogueVersionAsync(string type)
            {
                var catalogue = await ReadAsync($"/design/activities/definitions?search={Uri.EscapeDataString(type)}");
                return catalogue.GetProperty("items").EnumerateArray().Select(row => row.GetProperty("definition"))
                    .Single(row => row.GetProperty("activityTypeKey").GetString() == type).GetProperty("headVersionId").GetString()!;
            }

            async Task<JsonElement> ReadAsync(string path, object? data = null, HttpClient? session = null)
            {
                session ??= client;
                using var response = data is null ? await session.GetAsync(path, token) : await session.PostAsJsonAsync(path, data, token);
                var body = await response.Content.ReadAsStringAsync(token);
                if (!response.IsSuccessStatusCode) throw new InvalidOperationException($"{path} returned {(int)response.StatusCode}: {body}");
                using var json = JsonDocument.Parse(body);
                return json.RootElement.Clone();
            }
        }
        finally { workspace.Delete(recursive: true); }

        static object Literal(object value) => new { expressionType = "Literal", value };
        static object RouteData(string producerNodeId) => new
        {
            expressionType = "ActivityResult", value = new { producerNodeId, projectionKey = "RouteData", isOptional = false }
        };
        static object BodyFrom(string producerNodeId) => new
        {
            expressionType = "JavaScript", value = new
            {
                language = "JavaScript", source = "args.route.id", resultType = new { alias = "System.Text.Json.JsonElement?", collectionKind = "single" },
                options = new { }, capabilityProfile = "binding-readonly-v1",
                parameters = new { route = new { kind = "ActivityResult", producerNodeId, projectionKey = "RouteData", isOptional = false } }
            }
        };
        static object Edge(string from, string to) => new { id = $"{from}-{to}", source = new { nodeId = from, port = "Done" }, target = new { nodeId = to } };
    }

    private sealed record StockWorkflowExecution(string PublishedActor, string TestActor, string ArtifactId, string SourceReferenceId);

    private static async Task RequireActivityTimelineAsync(HttpClient session, string route, string run, CancellationToken token)
    {
        using var timeline = await session.GetAsync($"{route}/activity-executions?limit=20", token);
        if (!timeline.IsSuccessStatusCode) throw new InvalidOperationException($"The activity timeline returned {(int)timeline.StatusCode}: {await timeline.Content.ReadAsStringAsync(token)}");
        using var firstPage = JsonDocument.Parse(await timeline.Content.ReadAsStringAsync(token));
        var activities = firstPage.RootElement.GetProperty("items").EnumerateArray().Select(row => row.GetProperty("execution")).ToArray();
        var ids = activities.Select(activity => activity.GetProperty("activityExecutionId").GetString()!).ToHashSet(StringComparer.Ordinal);
        var child = activities.FirstOrDefault(activity => activity.GetProperty("provenance")
            .TryGetProperty("parentActivityExecutionId", out var parent) && parent.GetString() is { } id && ids.Contains(id));
        Require(activities.Length == ids.Count && activities.Length > 1 && child.ValueKind != JsonValueKind.Undefined &&
                firstPage.RootElement.GetProperty("totalCount").GetInt64() == activities.Length &&
                activities.Select(activity => activity.GetProperty("executionSequence").GetInt64()).SequenceEqual(
                    Enumerable.Range(1, activities.Length).Select(sequence => (long)sequence)) &&
                activities.All(activity => activity.GetProperty("workflowExecutionId").GetString() == run &&
                    activity.GetProperty("status").GetString() == "Completed" &&
                    activity.GetProperty("scheduledAt").GetDateTimeOffset() <= activity.GetProperty("startedAt").GetDateTimeOffset() &&
                    activity.GetProperty("startedAt").GetDateTimeOffset() <= activity.GetProperty("completedAt").GetDateTimeOffset()),
            "the standard activity timeline shows the committed order, nesting and turn times for the exact kernel run");

        var childId = child.GetProperty("activityExecutionId").GetString()!;
        var encodedChild = Uri.EscapeDataString(childId);
        using var browse = await session.GetAsync($"{route}/activity-executions?limit=1&anchorActivityExecutionId={encodedChild}", token);
        var browseBody = await browse.Content.ReadAsStringAsync(token);
        if (!browse.IsSuccessStatusCode) throw new InvalidOperationException($"Activity browse returned {(int)browse.StatusCode}: {browseBody}");
        using var page = JsonDocument.Parse(browseBody);
        Require(page.RootElement.GetProperty("totalCount").GetInt64() == activities.Length &&
                page.RootElement.GetProperty("items").EnumerateArray().Single().GetProperty("execution")
                    .GetProperty("activityExecutionId").GetString() == childId,
            "standard activity browsing anchors on the exact activity execution");
        var previousCursor = page.RootElement.GetProperty("previousCursor").GetString()!;
        using var prior = await session.GetAsync($"{route}/activity-executions?limit=1&cursor={Uri.EscapeDataString(previousCursor)}", token);
        if (!prior.IsSuccessStatusCode) throw new InvalidOperationException($"Activity continuation returned {(int)prior.StatusCode}: {await prior.Content.ReadAsStringAsync(token)}");
        using var priorPage = JsonDocument.Parse(await prior.Content.ReadAsStringAsync(token));
        Require(priorPage.RootElement.GetProperty("totalCount").GetInt64() == activities.Length &&
                priorPage.RootElement.GetProperty("items").EnumerateArray().Single().GetProperty("execution")
                    .GetProperty("activityExecutionId").GetString() == child.GetProperty("provenance").GetProperty("parentActivityExecutionId").GetString(),
            "the standard activity continuation returns the prior execution in the committed timeline");

        using var inspection = await session.GetAsync($"{route}/activity-executions/{encodedChild}", token);
        var inspectionBody = await inspection.Content.ReadAsStringAsync(token);
        if (!inspection.IsSuccessStatusCode) throw new InvalidOperationException($"Activity inspection returned {(int)inspection.StatusCode}: {inspectionBody}");
        using var point = JsonDocument.Parse(inspectionBody);
        Require(point.RootElement.GetProperty("workflowExecutionId").GetString() == run &&
                point.RootElement.GetProperty("activityExecutionId").GetString() == childId &&
                point.RootElement.GetProperty("completedAt").GetString() == child.GetProperty("completedAt").GetString(),
            "standard activity inspection matches the committed activity in the timeline");
    }
}
