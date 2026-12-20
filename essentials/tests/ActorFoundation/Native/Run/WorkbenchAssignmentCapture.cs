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
        const string lifecycleWorkflow = "capture-payload-lifecycle";
        const string ephemeralWorkflow = "capture-ephemeral";
        const string variable = "synthetic-balance";
        const string result = "independent terminal result";
        const string journalValue = "9876543210";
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
            string unselectedDefinition;
            string lifecycleDefinition;
            (string Definition, JsonElement Publication) ephemeral;
            using (var publisher = Start())
            using (var client = await SignInAsync(publisher))
            {
                settings["AssignmentCaptureDefinition"] = (await PublishAsync(client, workflow, capture: true, lifecycle: false)).Definition;
                lifecycleDefinition = (await PublishAsync(client, lifecycleWorkflow, capture: true)).Definition;
                unselectedDefinition = (await PublishAsync(client, "capture-unselected", capture: false)).Definition;
                ephemeral = await PublishAsync(client, ephemeralWorkflow, capture: true, lifecycle: false, ephemeral: true);
                defaultOff = await InvokeAsync(client, workflow);
                await RequireCompletedAsync(client, defaultOff, expectedBalance: 120);
                await CheckEventOutputAsync(client);
                Require((await ReadAsync(client, CapturePath(defaultOff))).GetProperty("items").GetArrayLength() == 0,
                    "an opted-in publication captures nothing while the host allowance is off");
                await publisher.StopAsync();
            }

            string threeWrites;
            using (var owner = Start(settings))
            using (var client = await SignInAsync(owner))
            {
                threeWrites = await InvokeAsync(client, workflow);
                await RequireCompletedAsync(client, threeWrites, expectedBalance: 120);
                await owner.StopAsync();
            }

            settings["AssignmentCaptureDefinition"] = ephemeral.Definition;
            using (var owner = Start(settings))
            using (var client = await SignInAsync(owner))
            {
                await using var db = OpenDatabase();
                var occurrenceCount = db.Database.SqlQueryRaw<long>("""
                    SELECT count(*) AS "Value" FROM "FoundationAssignmentOccurrences" WHERE "Tenant" = 'default'
                    """);
                var before = await occurrenceCount.SingleAsync(token);
                var artifact = ephemeral.Publication.GetProperty("artifactId").GetString()!;
                var reference = ephemeral.Publication.GetProperty("sourceReferenceId").GetString()!;
                var executed = await ReadAsync(client, $"/runtime/workflows/executables/{Uri.EscapeDataString(artifact)}/execute",
                    new { sourceReferenceId = reference });
                Require(executed.GetProperty("persistenceOutcome").GetString() == "Volatile" &&
                    executed.GetProperty("actorStatus").GetString() == "Finished" &&
                    (!executed.TryGetProperty("workflowExecutionId", out var executionId) || executionId.ValueKind == JsonValueKind.Null),
                    $"the capture-approved Ephemeral publication completes inline without a durable run ({executed.GetRawText()})");
                var envelope = executed.GetProperty("envelopeId").GetString()!;
                using var history = await client.GetAsync(CapturePath(envelope), token);
                Require(history.StatusCode == HttpStatusCode.NotFound && await occurrenceCount.SingleAsync(token) == before,
                    "the Ephemeral start leaves no assignment history or stored occurrences");
                await owner.StopAsync();
            }

            string run;
            settings["AssignmentCaptureDefinition"] = lifecycleDefinition;
            using (var owner = Start(settings))
            using (var client = await SignInAsync(owner))
            {
                if (postgres) await ArmCommitRetryAsync();
                run = await InvokeAsync(client, lifecycleWorkflow);
                await RequireCompletedAsync(client, run);
                if (postgres) await VerifyCommitRetryAsync();
                await owner.StopAsync();
            }

            // The value was captured on the previous host. A default-off restart still serves and expires it.
            string?[] activityIds;
            settings["AssignmentCaptureDefinition"] = unselectedDefinition;
            using (var reopened = Start(settings))
            using (var client = await SignInAsync(reopened))
            {
                await RequireThreeWritesAsync(client, threeWrites);
                var history = await ReadAsync(client, CapturePath(run));
                var rows = history.GetProperty("items").EnumerateArray().ToArray();
                Require(rows.Length == 5 && rows.All(row => row.GetProperty("declaration").GetString() == variable) &&
                    rows.Select(row => row.GetProperty("revision").GetInt64()).Distinct().Count() == 1 &&
                    rows.Select(row => row.GetProperty("ordinal").GetInt32()).SequenceEqual([1, 2, 3, 4, 5]),
                    $"five exact assignments survive restart in their original commit order ({history.GetRawText()})");
                activityIds = rows.Select(row => row.GetProperty("activityExecution").GetString()).ToArray();
                var unselected = await InvokeAsync(client, "capture-unselected");
                await RequireCompletedAsync(client, unselected);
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
                    new[] { "110", "125", "120", journalValue }.All(expected => NoJournalValue(activityHistory, expected)),
                    "each occurrence names the responsible committed activity and the routine journal contains no captured values");

                using var anonymous = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { BaseAddress = client.BaseAddress };
                using var denied = await anonymous.GetAsync(PayloadPath(run, rows[0]), token);
                Require(denied.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden &&
                    !(await denied.Content.ReadAsStringAsync(token)).Contains("110", StringComparison.Ordinal),
                    "the normal unauthenticated route cannot disclose a payload");

                if (postgres)
                {
                    await using var audit = OpenDatabase();
                    await audit.Database.ExecuteSqlRawAsync("""
                        ALTER TABLE "FoundationAssignmentPayloadReads"
                        ADD CONSTRAINT fixture_audit_unavailable CHECK (false) NOT VALID
                        """, token);
                    try
                    {
                        using var unavailable = await client.GetAsync(PayloadPath(run, rows[0]), token);
                        var status = (int)unavailable.StatusCode;
                        Require(status >= 500, $"a durable audit failure returns a server error (HTTP {status})");
                        Require(!(await unavailable.Content.ReadAsStringAsync(token)).Contains("110", StringComparison.Ordinal),
                            "a durable audit failure withholds the original JSON");
                    }
                    finally
                    {
                        await audit.Database.ExecuteSqlRawAsync("""
                            ALTER TABLE "FoundationAssignmentPayloadReads" DROP CONSTRAINT fixture_audit_unavailable
                            """, token);
                    }
                }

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
                while (!await db.Database.SqlQuery<bool>($"""
                    SELECT count(*) = 0 AS "Value" FROM "FoundationAssignmentPayloads"
                    WHERE "Tenant" = 'default' AND "Reference" = {run} AND "Ordinal" IN (1, 2)
                    """).SingleAsync(token))
                    await Task.Delay(150, token);
                Require(true, "the maintenance sweep physically removes the due payload without a read");
                await reopened.StopAsync();
            }

            using (var retired = Start())
            using (var client = await SignInAsync(retired))
            {
                var after = (await ReadAsync(client, CapturePath(run))).GetProperty("items").EnumerateArray().ToArray();
                Require(after.Select(row => row.GetProperty("activityExecution").GetString()).SequenceEqual(activityIds) &&
                    after.Select(row => row.GetProperty("status").GetString()).SequenceEqual(["Erased", "Expired", "Captured", "Captured", "Omitted"]),
                    "after another restart, both lifetime changes preserve occurrence identity and order");
                Require((await ReadAsync(client, PayloadPath(run, after[0]))).GetProperty("status").GetString() == "Erased" &&
                    (await ReadAsync(client, PayloadPath(run, after[1]))).GetProperty("status").GetString() == "Expired",
                    "the ordinary path distinguishes the erased and expired payloads after restart");
                await RequireCompletedAsync(client, defaultOff, expectedBalance: 120);
                await RequireCompletedAsync(client, run);
                await retired.StopAsync();
            }

            if (!postgres) await VerifyNativeDestinationsAsync(workspace.FullName, token);
        }
        finally { workspace.Delete(recursive: true); }

        WorkbenchProcess Start(IReadOnlyDictionary<string, string>? policy = null) =>
            WorkbenchProcess.StartStock(executable, workspace, sqlite, kernelSettings: policy);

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

            async Task ArmCommitRetryAsync()
        {
            await using var db = OpenDatabase();
            // The one-shot sequence survives the aborted transaction. The first store attempt fails
            // while writing the sidecar, after occurrence metadata was staged and before it can commit.
            await db.Database.ExecuteSqlRawAsync("""
                CREATE SEQUENCE fixture_assignment_attempt;
                CREATE FUNCTION fixture_retry_assignment() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    IF NEW."Ordinal" = 1 AND nextval('fixture_assignment_attempt') = 1 THEN
                        RAISE EXCEPTION 'fixture retry after checkpoint staging' USING ERRCODE = '40001';
                    END IF;
                    RETURN NEW;
                END;
                $$;
                CREATE TRIGGER fixture_retry_assignment BEFORE INSERT ON "FoundationAssignmentPayloads"
                    FOR EACH ROW EXECUTE FUNCTION fixture_retry_assignment();
                """, token);
        }

        async Task VerifyCommitRetryAsync()
        {
            await using var db = OpenDatabase();
            Require(await db.Database.SqlQueryRaw<long>("""
                SELECT last_value AS "Value" FROM fixture_assignment_attempt
                """).SingleAsync(token) == 2, "the fenced checkpoint retried after the sidecar's first transaction aborted");
            await db.Database.ExecuteSqlRawAsync("""
                DROP TRIGGER fixture_retry_assignment ON "FoundationAssignmentPayloads";
                DROP FUNCTION fixture_retry_assignment();
                DROP SEQUENCE fixture_assignment_attempt;
                """, token);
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

        async Task<(string Definition, JsonElement Publication)> PublishAsync(HttpClient client, string name, bool capture,
            bool lifecycle = true, bool ephemeral = false)
        {
            var type = new { alias = lifecycle ? "System.Int64?" : "Int64", collectionKind = "single" };
            var setOutput = new
            {
                nodeId = "result", activityVersionId = "elsa.intrinsic.set-output@1", outputs = Array.Empty<object>(),
                intrinsic = new { kind = "setOutput", valueType = new { alias = "System.Text.Json.JsonElement?", collectionKind = "single" } },
                inputs = new object[] { Input("name", "Result"), new { referenceKey = "value", value = new
                {
                    expressionType = "JavaScript",
                    value = new { language = "JavaScript", source = $"({{ message: {JsonSerializer.Serialize(result)}, finalBalance: args.balance }})",
                        resultType = new { alias = "System.Text.Json.JsonElement?", collectionKind = "single" },
                        options = new { }, capabilityProfile = "binding-readonly-v1",
                        parameters = new { balance = new { kind = "Variable", declaringScopeNodeId = "workflow", variableKey = variable } } }
                } } }
            };
            List<object> activities = [];
            if (!ephemeral) activities.Add(await NodeAsync("entry", "Elsa.HttpEndpoint",
                [("Path", $"core-preview/{name}"), ("CanStartWorkflow", true), ("SupportedMethods", new[] { "POST" })]));
            activities.AddRange([Assign("one", 110), Assign("two", 125), Assign("three", 120)]);
            if (lifecycle) activities.AddRange([Assign("clear", null), Assign("over-budget", 9876543210L)]);
            activities.Add(setOutput);
            if (!ephemeral) activities.Add(await NodeAsync("answer", "Elsa.WriteHttpResponse", [("StatusCode", 200), ("Body", "done")]));
            var root = await NodeAsync("root", "Elsa.Sequence", [], new
            {
                kind = "elsa.sequence.structure", schemaVersion = "1.0.0", payload = new { activities }
            });

            var submitted = await ReadAsync(client, "/design/workflows/definitions/submit", new
            {
                name, state = new
                {
                    rootActivity = root, variables = new[] { new { referenceKey = variable, name = "@Balance", type,
                        @default = Literal(0), captureAssignments = capture } },
                    inputs = Array.Empty<object>(), outputs = Array.Empty<object>(),
                    strategyOptions = ephemeral ? new { persistenceMode = "Ephemeral" } : null
                }
            });
            var version = submitted.GetProperty("version").GetProperty("id").GetString()!;
            var publication = await ReadAsync(client, $"/publishing/workflows/{Uri.EscapeDataString(version)}/publish", new { });
            return (submitted.GetProperty("definition").GetProperty("id").GetString()!, publication);

            object Assign(string node, object? value) => new
            {
                nodeId = node, activityVersionId = "elsa.intrinsic.set@1", outputs = Array.Empty<object>(),
                intrinsic = new { kind = "set", valueType = type, variable = new { referenceKey = variable, declaringScopeId = "workflow" } },
                inputs = value is null
                    ? new[] { new { referenceKey = "value", value = new { expressionType = "JavaScript", value = new
                        { language = "JavaScript", source = "null", resultType = type, options = new { },
                            capabilityProfile = "binding-readonly-v1", parameters = new { } } } } }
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

        async Task CheckEventOutputAsync(HttpClient client)
        {
            const string eventName = "variable-capture-s15-result";
            const string message = "Hello from event publisher!";
            var payloadType = new { alias = "System.Text.Json.JsonElement?", collectionKind = "single" };
            var listenerStart = await NodeAsync("event", "Elsa.Event",
                [("EventName", Literal(eventName)), ("CanStartWorkflow", Literal(true))]);
            var assignResult = new
            {
                nodeId = "listener-result", activityVersionId = "elsa.intrinsic.set-output@1", outputs = Array.Empty<object>(),
                intrinsic = new { kind = "setOutput", valueType = payloadType },
                inputs = new object[] { Input("name", "Result"), new { referenceKey = "value", value = new
                    { expressionType = "ActivityResult", value = new { producerNodeId = "event", projectionKey = "Payload", isOptional = false } } } }
            };
            var listener = await PublishAsync("capture-s15-listener", [listenerStart, assignResult]);
            var emit = await NodeAsync("emit", "Elsa.PublishEvent",
                [("EventName", Literal(eventName)), ("Payload", Literal(new { message }))]);
            var published = await PublishAsync("capture-s15-publisher", [emit]);
            var artifact = published.Publication.GetProperty("artifactId").GetString()!;
            var reference = published.Publication.GetProperty("sourceReferenceId").GetString()!;
            await ReadAsync(client, $"/runtime/workflows/executables/{Uri.EscapeDataString(artifact)}/execute", new { sourceReferenceId = reference });
            var definition = Uri.EscapeDataString(listener.Definition);
            while (true)
            {
                var page = await ReadAsync(client, $"/runtime/workflows/instances/page?definitionId={definition}&status=Completed");
                var items = page.GetProperty("items");
                if (items.GetArrayLength() > 0)
                {
                    var execution = items[0].GetProperty("workflowExecutionId").GetString()!;
                    var details = await ReadAsync(client, RunPath(execution));
                    Require(details.GetProperty("outputs").GetProperty("Result").GetProperty("value").GetProperty("message").GetString() == message &&
                        (await ReadAsync(client, CapturePath(execution))).GetProperty("items").GetArrayLength() == 0,
                        "the S-15 event-output assertion reads the event's Result.message with capture disabled");
                    break;
                }
                await Task.Delay(50, token);
            }

            async Task<(string Definition, JsonElement Publication)> PublishAsync(string name, object[] activities)
            {
                var root = await NodeAsync("root", "Elsa.Sequence", [], new
                {
                    kind = "elsa.sequence.structure", schemaVersion = "1.0.0", payload = new { activities }
                });
                var submitted = await ReadAsync(client, "/design/workflows/definitions/submit", new
                {
                    name, state = new { rootActivity = root, variables = Array.Empty<object>(),
                        inputs = Array.Empty<object>(), outputs = Array.Empty<object>() }
                });
                var version = Uri.EscapeDataString(submitted.GetProperty("version").GetProperty("id").GetString()!);
                var publication = await ReadAsync(client, $"/publishing/workflows/{version}/publish", new { });
                return (submitted.GetProperty("definition").GetProperty("id").GetString()!, publication);
            }

            async Task<object> NodeAsync(string node, string key, (string Key, object Expression)[] inputs, object? structure = null)
            {
                var catalog = await ReadAsync(client, $"/design/activities/definitions?search={Uri.EscapeDataString(key)}");
                var version = catalog.GetProperty("items").EnumerateArray().Select(row => row.GetProperty("definition"))
                    .Single(item => item.GetProperty("activityTypeKey").GetString() == key).GetProperty("headVersionId").GetString();
                return new { nodeId = node, activityVersionId = version, structure, outputs = Array.Empty<object>(),
                    inputs = inputs.Select(pair => new { referenceKey = pair.Key, value = pair.Expression }) };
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

        async Task RequireThreeWritesAsync(HttpClient client, string id)
        {
            var rows = (await ReadAsync(client, CapturePath(id))).GetProperty("items").EnumerateArray().ToArray();
            Require(rows.Length == 3 && rows.All(row => row.GetProperty("status").GetString() == "Captured" &&
                    row.GetProperty("declaration").GetString() == variable) &&
                rows.Select(row => row.GetProperty("revision").GetInt64()).Distinct().Count() == 1 &&
                rows.Select(row => row.GetProperty("ordinal").GetInt32()).SequenceEqual([1, 2, 3]),
                "the three-write publication retains exactly three captured occurrences in one commit after restart");
            var activityHistory = await ReadAsync(client, RunPath(id) + "/history?limit=100");
            var ids = activityHistory.GetProperty("items").EnumerateArray()
                .Where(item => item.GetProperty("name").GetString() == "ActivityStarted")
                .ToDictionary(item => item.GetProperty("executableNodeId").GetString()!,
                    item => item.GetProperty("activityExecutionId").GetString(), StringComparer.Ordinal);
            Require(rows.Select(row => row.GetProperty("activityExecution").GetString())
                .SequenceEqual(new[] { "one", "two", "three" }.Select(node => ids[node])),
                "all three records identify the exact activity executions");
            int[] expected = [110, 125, 120];
            for (var index = 0; index < expected.Length; index++)
                Require((await ReadAsync(client, PayloadPath(id, rows[index]))).GetProperty("value").GetInt32() == expected[index],
                    $"the three-write publication returns original value {expected[index]}");
            await using var db = OpenDatabase();
            Require(await db.Database.SqlQuery<bool>($"""
                SELECT count(*) = 3 AND min(length("Subject")) > 0 AND min(length("Correlation")) > 0 AS "Value"
                FROM "FoundationAssignmentPayloadReads" WHERE "Tenant" = 'default' AND "Reference" = {id}
                """).SingleAsync(token), "all three reads have attributed audit rows");
            await RequireCompletedAsync(client, id, expectedBalance: 120);
        }

        async Task RequireCompletedAsync(HttpClient client, string run, long expectedBalance = 9876543210L)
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
                var output = details.GetProperty("outputs").GetProperty("Result").GetProperty("value");
                Require(state == "Completed" && output.GetProperty("message").GetString() == result &&
                    output.GetProperty("finalBalance").GetInt64() == expectedBalance,
                    $"ordinary output retains final assigned value {expectedBalance}");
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

        static bool NoJournalValue(JsonElement json, string expected) => json.ValueKind switch
        {
            JsonValueKind.Array => json.EnumerateArray().All(item => NoJournalValue(item, expected)),
            JsonValueKind.Object => json.EnumerateObject().All(entry => NoJournalValue(entry.Value, expected)),
            JsonValueKind.Number => json.GetRawText() != expected,
            JsonValueKind.String => json.GetString() != expected,
            _ => true
        };

        static string RunPath(string id) => $"/runtime/workflows/instances/{Uri.EscapeDataString(id)}";
        static string CapturePath(string id) => RunPath(id) + "/history/variable-assignments";
        static string PayloadPath(string id, JsonElement row) =>
            $"{CapturePath(id)}/{row.GetProperty("revision").GetInt64()}/{row.GetProperty("ordinal").GetInt32()}/payload";
        static object Literal(object? value) => new { expressionType = "Literal", value };
        static object Input(string key, object? value) => new { referenceKey = key, value = Literal(value) };
    }
}
