using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Kernel.EntityFramework;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Elsa.Workbench.Qualification;

internal static partial class WorkbenchPostgresPreview
{
    internal static async Task RunAssignmentCaptureAsync(string executable, bool postgres)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var token = deadline.Token;
        var workspace = Directory.CreateTempSubdirectory("elsa-assignment-capture-");
        var sqlite = postgres ? null : Path.Combine(workspace.FullName, "actor.sqlite");
        const string workflow = "capture-approved-variable";
        const string variable = "synthetic-balance";
        const string result = "independent terminal result";
        const string journalValue = "9876543210";
        var type = new { alias = "Int64", collectionKind = "single" };
        var settings = new Dictionary<string, string>
        {
            ["AssignmentCaptureVariable"] = variable,
            ["AssignmentCaptureShape"] = "Number",
            ["AssignmentCaptureTurnBytes"] = "13",
            ["AssignmentCaptureRetentionSeconds"] = "120"
        };
        try
        {
            string defaultOff;
            using (var publisher = Start())
            using (var client = await SignInAsync(publisher))
            {
                settings["AssignmentCaptureDefinition"] = await PublishAsync(client, workflow, capture: true);
                await PublishAsync(client, "capture-unselected", capture: false);
                defaultOff = await InvokeAsync(client, workflow);
                await RequireCompletedAsync(client, defaultOff);
                Require((await ReadAsync(client, CapturePath(defaultOff))).GetProperty("items").GetArrayLength() == 0,
                    "an opted-in publication captures nothing while the host allowance is off");
                await publisher.StopAsync();
            }

            string run;
            string unselected;
            using (var owner = Start(settings))
            using (var client = await SignInAsync(owner))
            {
                run = await InvokeAsync(client, workflow);
                unselected = await InvokeAsync(client, "capture-unselected");
                await RequireCompletedAsync(client, run);
                await RequireCompletedAsync(client, unselected);
                await owner.StopAsync();
            }

            // The value was captured on the previous host. A default-off restart still serves and expires it.
            using (var reopened = Start())
            using (var client = await SignInAsync(reopened))
            {
                var history = await ReadAsync(client, CapturePath(run));
                var rows = history.GetProperty("items").EnumerateArray().ToArray();
                Require(rows.Length == 5 && rows.All(row => row.GetProperty("declaration").GetString() == variable) &&
                    rows.Select(row => row.GetProperty("revision").GetInt64()).Distinct().Count() == 1 &&
                    rows.Select(row => row.GetProperty("ordinal").GetInt32()).SequenceEqual([1, 2, 3, 4, 5]),
                    $"five exact assignments survive restart in their original commit order ({history.GetRawText()})");
                Require(rows.All(row => !row.TryGetProperty("value", out _)) &&
                    (await ReadAsync(client, CapturePath(unselected))).GetProperty("items").GetArrayLength() == 0,
                    "structural assignment history has no values and an unselected workflow adds no assignments");
                var activityHistory = await ReadAsync(client, RunPath(run) + "/history?limit=100");
                var starts = activityHistory.GetProperty("items").EnumerateArray()
                    .Where(item => item.GetProperty("name").GetString() == "ActivityStarted")
                    .ToDictionary(item => item.GetProperty("executableNodeId").GetString()!,
                        item => item.GetProperty("activityExecutionId").GetString(), StringComparer.Ordinal);
                var keys = new[] { "one", "two", "three", "clear", "over-budget" };
                Require(rows.Select(row => row.GetProperty("activityExecution").GetString()).SequenceEqual(keys.Select(key => starts[key])) &&
                    !activityHistory.GetRawText().Contains(journalValue, StringComparison.Ordinal),
                    "each occurrence names the responsible committed activity and the routine journal contains no captured values");

                using var anonymous = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { BaseAddress = client.BaseAddress };
                using var denied = await anonymous.GetAsync(PayloadPath(run, rows[0]), token);
                Require(denied.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden &&
                    !(await denied.Content.ReadAsStringAsync(token)).Contains("110", StringComparison.Ordinal),
                    "the normal unauthenticated route cannot disclose a payload");

                var expected = new[] { 110, 125, 120 };
                for (var index = 0; index < expected.Length; index++)
                {
                    var value = await ReadAsync(client, PayloadPath(run, rows[index]));
                    Require(value.GetProperty("status").GetString() == "Captured" &&
                        value.GetProperty("value").GetInt32() == expected[index],
                        $"the authorized route reads original JSON number {expected[index]} after restart");
                }
                var presentNull = await ReadAsync(client, PayloadPath(run, rows[3]));
                var omitted = await ReadAsync(client, PayloadPath(run, rows[4]));
                Require(presentNull.GetProperty("status").GetString() == "Captured" &&
                    presentNull.GetProperty("value").ValueKind == JsonValueKind.Null &&
                    omitted.GetProperty("status").GetString() == "Omitted" && omitted.GetProperty("value").ValueKind == JsonValueKind.Null,
                    "captured JSON null and quota omission retain distinct statuses");

                await using var db = OpenDatabase();
                Require(await db.Database.SqlQuery<bool>($"""
                    SELECT count(*) = 4 AND min(length("Subject")) > 0 AND min(length("Correlation")) > 0 AS "Value"
                    FROM "FoundationAssignmentPayloadReads" WHERE "Tenant" = 'default' AND "Reference" = {run}
                    """).SingleAsync(token), "each disclosed JSON value has one attributed audit row");
                using var erased = await client.DeleteAsync(PayloadPath(run, rows[0]), token);
                Require(erased.StatusCode == HttpStatusCode.NoContent, "the ordinary authorized DELETE erases the selected copy");

                // Make one known fixture occurrence due without holding the packaged journey for the whole retention window.
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    UPDATE "FoundationAssignmentPayloads" SET "ExpiresAt" = 0
                    WHERE "Tenant" = 'default' AND "Reference" = {run} AND "Ordinal" = 2
                    """, token);
                Require((await ReadAsync(client, PayloadPath(run, rows[0]))).GetProperty("status").GetString() == "Erased" &&
                    (await ReadAsync(client, PayloadPath(run, rows[1]))).GetProperty("status").GetString() == "Expired",
                    "the ordinary path distinguishes erasure from expiry");
                Require(await db.Database.SqlQuery<bool>($"""
                    SELECT count(*) = 0 AS "Value" FROM "FoundationAssignmentPayloads"
                    WHERE "Tenant" = 'default' AND "Reference" = {run} AND "Ordinal" IN (1, 2)
                    """).SingleAsync(token), "erased and expired payloads no longer occupy their independent rows");
                var after = (await ReadAsync(client, CapturePath(run))).GetProperty("items").EnumerateArray().ToArray();
                Require(after.Select(row => row.GetProperty("activityExecution").GetString())
                        .SequenceEqual(rows.Select(row => row.GetProperty("activityExecution").GetString())) &&
                    after.Select(row => row.GetProperty("status").GetString()).SequenceEqual(["Erased", "Expired", "Captured", "Captured", "Omitted"]),
                    "lifetime changes preserve occurrence identity and order");
                await RequireCompletedAsync(client, defaultOff);
                await RequireCompletedAsync(client, run);
                await reopened.StopAsync();
            }
        }
        finally { workspace.Delete(recursive: true); }

        WorkbenchProcess Start(IReadOnlyDictionary<string, string>? policy = null) =>
            WorkbenchProcess.StartStock(executable, workspace, sqlite, policy);

        KernelDb OpenDatabase()
        {
            var options = new DbContextOptionsBuilder<KernelDb>();
            if (postgres)
            {
                var connection = Environment.GetEnvironmentVariable("KERNEL_WORKBENCH_ACTOR_POSTGRES")
                    ?? throw new InvalidOperationException("Supply the disposable Workbench Actor database.");
                options.UseNpgsql(connection);
                return KernelDb.ForPostgresRootShipped(options.Options);
            }

            options.UseSqlite(new SqliteConnectionStringBuilder { DataSource = sqlite, ForeignKeys = true, Pooling = false }.ToString());
            return KernelDb.ForSqliteRootRuntime(options.Options, new());
        }

            async Task<HttpClient> SignInAsync(WorkbenchProcess host)
        {
            var address = new Uri(await host.ListeningAsync(token));
            Require(address.IsLoopback && address.Port != 5095, "the stock fixture has a dedicated loopback listener");
            var client = new HttpClient(new HttpClientHandler { CookieContainer = new(), AllowAutoRedirect = false }) { BaseAddress = address };
            while (true)
            {
                using var ready = await client.GetAsync("/health/ready", token);
                if (ready.IsSuccessStatusCode) break;
                var body = await ready.Content.ReadAsStringAsync(token);
                if (ready.StatusCode != HttpStatusCode.ServiceUnavailable || body.Contains("shell_activation_failed", StringComparison.Ordinal))
                    throw new InvalidOperationException($"The Workbench could not become ready ({(int)ready.StatusCode}: {body}).");
                await Task.Delay(100, token);
            }
            using var login = await client.PostAsJsonAsync("/_elsa/identity/login", new { username = "admin", password = "Password123!" }, token);
            login.EnsureSuccessStatusCode();
            return client;
        }

        async Task<string> PublishAsync(HttpClient client, string name, bool capture)
        {
            var start = await NodeAsync("entry", "Elsa.Activities.Http.Activities.HttpEndpoint",
                [("Path", $"core-preview/{name}"), ("CanStartWorkflow", true), ("SupportedMethods", new[] { "POST" })]);
            var answer = await NodeAsync("answer", "Elsa.Activities.Http.Activities.WriteHttpResponse", [("StatusCode", 200), ("Body", "done")]);
            var setOutput = new
            {
                nodeId = "result", activityVersionId = "elsa.intrinsic.set-output@1", outputs = Array.Empty<object>(),
                intrinsic = new { kind = "setOutput", valueType = new { alias = "JsonElement", collectionKind = "single" } },
                inputs = new[] { Input("name", "Result"), Input("value", new { message = result }) }
            };
            var root = await NodeAsync("root", "Elsa.Activities.Sequence.Activities.Sequence", [], new
            {
                kind = "elsa.sequence.structure", schemaVersion = "1.0.0",
                payload = new { activities = new[] { start, Assign("one", 110), Assign("two", 125), Assign("three", 120),
                    Assign("clear", null), Assign("over-budget", 9876543210L), setOutput, answer } }
            });

            var submitted = await ReadAsync(client, "/design/workflows/definitions/submit", new
            {
                name, state = new
                {
                    rootActivity = root, variables = new[] { new { referenceKey = variable, name = "Balance", type,
                        @default = Literal(0), captureAssignments = capture } },
                    inputs = Array.Empty<object>(), outputs = Array.Empty<object>()
                }
            });
            var version = submitted.GetProperty("version").GetProperty("id").GetString()!;
            await ReadAsync(client, $"/publishing/workflows/{Uri.EscapeDataString(version)}/publish", new { });
            return submitted.GetProperty("definition").GetProperty("id").GetString()!;

            object Assign(string node, object? value) => new
            {
                nodeId = node, activityVersionId = "elsa.intrinsic.set@1", outputs = Array.Empty<object>(),
                intrinsic = new { kind = "set", valueType = type, variable = new { referenceKey = variable, declaringScopeId = "workflow" } },
                inputs = value is null
                    ? new[] { new { referenceKey = "value", value = new { expressionType = "JavaScript", value = new
                        { language = "JavaScript", source = "null", resultType = type, options = new { },
                            capabilityProfile = "binding-pure-v1", parameters = new { } } } } }
                    : new[] { Input("value", value) }
            };

            async Task<object> NodeAsync(string node, string key, (string Key, object Value)[] inputs, object? structure = null)
            {
                var catalog = await ReadAsync(client, $"/design/activities/definitions?search={Uri.EscapeDataString(key)}");
                var versionId = catalog.GetProperty("items").EnumerateArray().Select(row => row.GetProperty("definition"))
                    .Single(item => item.GetProperty("activityTypeKey").GetString() == key).GetProperty("headVersionId").GetString();
                return new { nodeId = node, activityVersionId = versionId, structure, outputs = Array.Empty<object>(),
                    inputs = inputs.Select(pair => Input(pair.Key, pair.Value)) };
            }
        }

        async Task<string> InvokeAsync(HttpClient client, string name)
        {
            while (true)
            {
                using var reply = await client.PostAsJsonAsync($"/workflows/http/core-preview/{name}", new { }, token);
                if (reply.StatusCode == HttpStatusCode.NotFound)
                {
                    await Task.Delay(50, token);
                    continue;
                }
                var body = await reply.Content.ReadAsStringAsync(token);
                Require(reply.StatusCode == HttpStatusCode.OK && body == "done", $"the published workflow runs normally ({(int)reply.StatusCode}: {body})");
                return reply.Headers.GetValues("X-Elsa-Workflow-Instance-Id").Single();
            }
        }

        async Task RequireCompletedAsync(HttpClient client, string run)
        {
            while (true)
            {
                var details = await ReadAsync(client, RunPath(run));
                var state = details.GetProperty("instance").GetProperty("status").GetString();
                if (state == "Running")
                {
                    await Task.Delay(50, token);
                    continue;
                }
                Require(state == "Completed" &&
                    details.GetProperty("outputs").GetProperty("Result").GetProperty("value").GetProperty("message").GetString() == result,
                    "the normal terminal result is available with or without assignment payloads");
                return;
            }
        }

        async Task<JsonElement> ReadAsync(HttpClient client, string path, object? data = null)
        {
            using var response = data is null ? await client.GetAsync(path, token) : await client.PostAsJsonAsync(path, data, token);
            var body = await response.Content.ReadAsStringAsync(token);
            if (!response.IsSuccessStatusCode) throw new InvalidOperationException($"{path} returned {(int)response.StatusCode}: {body}");
            return JsonSerializer.Deserialize<JsonElement>(body);
        }

        static string RunPath(string id) => $"/runtime/workflows/instances/{Uri.EscapeDataString(id)}";
        static string CapturePath(string id) => RunPath(id) + "/history/variable-assignments";
        static string PayloadPath(string id, JsonElement row) =>
            $"{CapturePath(id)}/{row.GetProperty("revision").GetInt64()}/{row.GetProperty("ordinal").GetInt32()}/payload";
        static object Literal(object? value) => new { expressionType = "Literal", value };
        static object Input(string key, object? value) => new { referenceKey = key, value = Literal(value) };
    }
}
