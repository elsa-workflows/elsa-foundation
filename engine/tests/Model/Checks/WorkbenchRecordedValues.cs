using Elsa.Workflows.Engine.Model.Checks;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Elsa.Workbench.Qualification;

internal static partial class WorkbenchChecks
{
    /// <summary>What a published workflow records of its steps, who can read it, and how it leaves the database.</summary>
    internal static async Task RunRecordedValuesAsync(string executable, bool postgres)
    {
        const string status = "order-paid-7391";
        const string scriptResult = "shipped-2846";
        const int turnBytes = 256;
        var oversized = new string('x', turnBytes);
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var token = deadline.Token;
        var workspace = Directory.CreateTempSubdirectory("elsa-recorded-values-");
        var sqlite = postgres ? null : Path.Combine(workspace.FullName, "actor.sqlite");
        try
        {
            string silent, recorded;
            JsonElement recording;
            using (var host = WorkbenchProcess.Start(executable, workspace, sqlite,
                engineSettings: new Dictionary<string, string> { ["RecordedValueTurnBytes"] = $"{turnBytes}" }))
            using (var client = await SignInAsync(host))
            {
                silent = await RunAsync(client, await PublishAsync(client, "records-nothing", strategy: null));
                recording = await PublishAsync(client, "records-values", new { valueRecording = new { } });
                if (postgres) await FailFirstWriteAsync();
                recorded = await RunAsync(client, recording);
                if (postgres) await RequireSecondWriteAsync();

                var before = await CountAsync();
                var ephemeral = await ExecuteAsync(client, await PublishAsync(client, "keeps-no-run",
                    new { persistenceMode = "Ephemeral", valueRecording = new { } }));
                Require(ephemeral.GetProperty("persistenceOutcome").GetString() == "Volatile" && await CountAsync() == before,
                    "an Ephemeral run records nothing, because it keeps no run to show the values in");
                await host.StopAsync();
            }

            // Another process reads what the first one recorded, although it does not record values itself.
            using (var host = WorkbenchProcess.Start(executable, workspace, sqlite,
                engineSettings: new Dictionary<string, string> { ["RecordValues"] = "false" }))
            using (var client = await SignInAsync(host))
            {
                foreach (var step in await StepsAsync(client, silent))
                    Require(step.Value.GetProperty("valueSnapshots").GetArrayLength() == 0, $"'{step.Key}' recorded nothing, because its workflow did not ask for it");

                var steps = await StepsAsync(client, recorded);
                var input = Value(steps["assign"], "activityInput");
                var variable = Value(steps["assign"], "variableWrite");
                var result = Value(steps["script"], "activityOutput");
                Require(await PayloadAsync(client, recorded, steps["assign"], input) == status, "a step's input survives a restart");
                Require(await PayloadAsync(client, recorded, steps["assign"], variable) == status &&
                    variable.GetProperty("name").GetString() == "Status", "a variable change survives a restart under the name the author gave the variable");
                Require(await PayloadAsync(client, recorded, steps["script"], result) == scriptResult, "a step's output survives a restart");

                var tooLarge = Value(steps["oversized"], "variableWrite");
                using (var absent = await client.GetAsync(PayloadPath(recorded, steps["oversized"], tooLarge), token))
                    Require(absent.StatusCode == HttpStatusCode.Conflict && Reason(tooLarge).Contains("too large", StringComparison.Ordinal),
                        "a value that does not fit is not recorded, and the run says so");

                var journal = (await ReadAsync(client, RunPath(recorded) + "/history?limit=100")).GetRawText();
                Require(!journal.Contains(status, StringComparison.Ordinal) && !journal.Contains(scriptResult, StringComparison.Ordinal),
                    "the run history contains no recorded value");

                using var anonymous = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { BaseAddress = client.BaseAddress };
                using (var denied = await anonymous.GetAsync(PayloadPath(recorded, steps["assign"], input), token))
                    Require(denied.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden &&
                        !(await denied.Content.ReadAsStringAsync(token)).Contains(status, StringComparison.Ordinal),
                        "a caller who is not signed in cannot read a recorded value");
                if (postgres) await RequireNoReadWithoutAuditAsync(client, PayloadPath(recorded, steps["assign"], input));

                await using var db = OpenDatabase();
                Require(await db.Database.SqlQuery<bool>($"""
                    SELECT count(*) = 3 AND min(length("Subject")) > 0 AND min(length("Correlation")) > 0 AS "Value"
                    FROM "elsa_engine_recorded_value_read" WHERE "Tenant" = 'default' AND "Reference" = {recorded}
                    """).SingleAsync(token), "each value that was read has one audit record with the reader and the request");

                using (var erased = await client.DeleteAsync(PayloadPath(recorded, steps["assign"], input), token))
                    Require(erased.StatusCode == HttpStatusCode.NoContent, "an authorized caller erases one value");
                // One value becomes due now, so that the check does not wait for the whole retention period.
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    UPDATE "elsa_engine_recorded_value" SET "ExpiresAt" = 0 WHERE "Tenant" = 'default' AND "Reference" = {recorded} AND "Kind" = 1
                    """, token);
                while (await db.Database.SqlQuery<bool>($"""
                    SELECT count(*) > 0 AS "Value" FROM "elsa_engine_recorded_value"
                    WHERE "Tenant" = 'default' AND "Reference" = {recorded} AND "Kind" = 1 AND "Payload" IS NOT NULL
                    """).SingleAsync(token))
                    await Task.Delay(150, token);

                steps = await StepsAsync(client, recorded);
                Require(Reason(Value(steps["assign"], "activityInput")).Contains("erased", StringComparison.Ordinal) &&
                    Reason(Value(steps["script"], "activityOutput")).Contains("retention period has passed", StringComparison.Ordinal),
                    "the run still shows that an erased and an expired value existed, and why they are gone");
                Require(await PayloadAsync(client, recorded, steps["assign"], Value(steps["assign"], "variableWrite")) == status,
                    "the other values of the run stay readable");

                var overruled = await RunAsync(client, recording);
                Require((await StepsAsync(client, overruled)).Values.All(step => step.GetProperty("valueSnapshots").GetArrayLength() == 0),
                    "a host that does not record values overrules the workflow");
                await host.StopAsync();
            }
        }
        finally { workspace.Delete(recursive: true); }

        EngineDb OpenDatabase()
        {
            var options = new DbContextOptionsBuilder<EngineDb>();
            if (postgres)
                return EngineDb.ForRoots(options.UseServer(Environment.GetEnvironmentVariable("ENGINE_WORKBENCH_ACTOR_POSTGRES")).Options);
            options.UseSqlite(new SqliteConnectionStringBuilder { DataSource = sqlite, Pooling = false }.ToString());
            return EngineDb.ForRoots(options.Options);
        }

        async Task<long> CountAsync()
        {
            await using var db = OpenDatabase();
            return await db.Database.SqlQueryRaw<long>("""SELECT count(*) AS "Value" FROM "elsa_engine_recorded_value" """).SingleAsync(token);
        }

        // The sequence keeps its value when the transaction rolls back, so only the first write of the turn fails.
        async Task FailFirstWriteAsync()
        {
            await using var db = OpenDatabase();
            await db.Database.ExecuteSqlRawAsync("""
                CREATE SEQUENCE fixture_recorded_value_attempt;
                CREATE FUNCTION fixture_fail_first_write() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    IF NEW."Ordinal" = 1 AND nextval('fixture_recorded_value_attempt') = 1 THEN
                        RAISE EXCEPTION 'fixture retry' USING ERRCODE = '40001';
                    END IF;
                    RETURN NEW;
                END;
                $$;
                CREATE TRIGGER fixture_fail_first_write BEFORE INSERT ON "elsa_engine_recorded_value"
                    FOR EACH ROW EXECUTE FUNCTION fixture_fail_first_write();
                """, token);
        }

        async Task RequireSecondWriteAsync()
        {
            await using var db = OpenDatabase();
            Require(await db.Database.SqlQueryRaw<long>("""SELECT last_value AS "Value" FROM fixture_recorded_value_attempt""").SingleAsync(token) >= 2,
                "a turn whose transaction failed writes its values once, with the retry");
            await db.Database.ExecuteSqlRawAsync("""
                DROP TRIGGER fixture_fail_first_write ON "elsa_engine_recorded_value";
                DROP FUNCTION fixture_fail_first_write();
                DROP SEQUENCE fixture_recorded_value_attempt;
                """, token);
        }

        async Task RequireNoReadWithoutAuditAsync(HttpClient client, string path)
        {
            await using var db = OpenDatabase();
            await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "elsa_engine_recorded_value_read" ADD CONSTRAINT fixture_audit_unavailable CHECK (false) NOT VALID""", token);
            using (var unavailable = await client.GetAsync(path, token))
                Require((int)unavailable.StatusCode >= 500 && !(await unavailable.Content.ReadAsStringAsync(token)).Contains(status, StringComparison.Ordinal),
                    "a read that cannot be audited returns no value");
            await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "elsa_engine_recorded_value_read" DROP CONSTRAINT fixture_audit_unavailable""", token);
        }

        async Task<HttpClient> SignInAsync(WorkbenchProcess host)
        {
            await host.WaitReadyAsync(token);
            var client = new HttpClient(new HttpClientHandler { CookieContainer = new(), AllowAutoRedirect = false })
            { BaseAddress = new Uri(await host.ListeningAsync(token)) };
            using var login = await client.PostAsJsonAsync("/_elsa/identity/login", new { username = "admin", password = "Password123!" }, token);
            Require(login.IsSuccessStatusCode, "the administrator signs in");
            return client;
        }

        async Task<JsonElement> PublishAsync(HttpClient client, string name, object? strategy)
        {
            var text = new { alias = "String", collectionKind = "single" };
            var root = await NodeAsync("root", "Elsa.Sequence", [], new
            {
                kind = "elsa.sequence.structure", schemaVersion = "1.0.0", payload = new
                {
                    activities = new[]
                    {
                        Assign("assign", status),
                        await NodeAsync("script", "Elsa.RunJavaScript", [Input("script", $"return '{scriptResult}';")]),
                        Assign("oversized", oversized)
                    }
                }
            });
            var submitted = await ReadAsync(client, "/design/workflows/definitions/submit", new
            {
                name, state = new
                {
                    rootActivity = root, variables = new[] { new { referenceKey = "status", name = "Status", type = text } },
                    inputs = Array.Empty<object>(), outputs = Array.Empty<object>(), strategyOptions = strategy
                }
            });
            var version = submitted.GetProperty("version").GetProperty("id").GetString()!;
            return await ReadAsync(client, $"/publishing/workflows/{Uri.EscapeDataString(version)}/publish", new { });

            object Assign(string node, string value) => new
            {
                nodeId = node, activityVersionId = "elsa.intrinsic.set@1", outputs = Array.Empty<object>(), inputs = new[] { Input("value", value) },
                intrinsic = new { kind = "set", valueType = text, variable = new { referenceKey = "status", declaringScopeId = "workflow" } }
            };

            async Task<object> NodeAsync(string node, string type, object[] inputs, object? structure = null)
            {
                var catalog = await ReadAsync(client, $"/design/activities/definitions?search={Uri.EscapeDataString(type)}");
                var version = catalog.GetProperty("items").EnumerateArray().Select(row => row.GetProperty("definition"))
                    .Single(row => row.GetProperty("activityTypeKey").GetString() == type).GetProperty("headVersionId").GetString();
                return new { nodeId = node, activityVersionId = version, structure, outputs = Array.Empty<object>(), inputs };
            }
        }

        Task<JsonElement> ExecuteAsync(HttpClient client, JsonElement publication) => ReadAsync(client,
            $"/runtime/workflows/executables/{Uri.EscapeDataString(publication.GetProperty("artifactId").GetString()!)}/execute",
            new { sourceReferenceId = publication.GetProperty("sourceReferenceId").GetString() });

        async Task<string> RunAsync(HttpClient client, JsonElement publication)
        {
            var run = (await ExecuteAsync(client, publication)).GetProperty("workflowExecutionId").GetString()!;
            while (true)
            {
                // The host accepts a run before its first turn commits, and until then the run cannot be found.
                using var response = await client.GetAsync(RunPath(run), token);
                if (response.StatusCode != HttpStatusCode.NotFound)
                {
                    var state = (await response.Content.ReadFromJsonAsync<JsonElement>(token)).GetProperty("instance").GetProperty("status").GetString();
                    if (state == "Completed") return run;
                    Require(state is "Pending" or "Running", $"the run completes normally ({state})");
                }
                await Task.Delay(50, token);
            }
        }

        // Each step ran once, so its authored id names its execution.
        async Task<Dictionary<string, JsonElement>> StepsAsync(HttpClient client, string run)
        {
            var steps = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
            var history = await ReadAsync(client, RunPath(run) + "/history?limit=100");
            foreach (var entry in history.GetProperty("items").EnumerateArray().Where(item => item.GetProperty("name").GetString() == "ActivityStarted"))
                steps.Add(entry.GetProperty("executableNodeId").GetString()!,
                    await ReadAsync(client, StepPath(run, entry.GetProperty("activityExecutionId").GetString()!)));
            return steps;
        }

        async Task<string?> PayloadAsync(HttpClient client, string run, JsonElement step, JsonElement value)
        {
            Require(value.GetProperty("captureState").GetString() == "payloadCaptured" && value.GetProperty("accessState").GetString() == "resolutionAvailable",
                "the step offers its recorded value to Studio");
            return (await ReadAsync(client, PayloadPath(run, step, value))).GetProperty("payload").GetString();
        }

        async Task<JsonElement> ReadAsync(HttpClient client, string path, object? data = null)
        {
            using var response = data is null ? await client.GetAsync(path, token) : await client.PostAsJsonAsync(path, data, token);
            var body = await response.Content.ReadAsStringAsync(token);
            if (!response.IsSuccessStatusCode) throw new InvalidOperationException($"{path} returned {(int)response.StatusCode}: {body}");
            return JsonDocument.Parse(body).RootElement;
        }

        static JsonElement Value(JsonElement step, string subject) => step.GetProperty("valueSnapshots").EnumerateArray()
            .Single(value => string.Equals(value.GetProperty("subject").GetString(), subject, StringComparison.OrdinalIgnoreCase));
        static string Reason(JsonElement value) => value.GetProperty("captureReason").GetString()!;
        static object Input(string key, string value) => new { referenceKey = key, value = new { expressionType = "Literal", value } };
        static string RunPath(string run) => $"/runtime/workflows/instances/{Uri.EscapeDataString(run)}";
        static string StepPath(string run, string step) => $"{RunPath(run)}/activity-executions/{Uri.EscapeDataString(step)}";
        static string PayloadPath(string run, JsonElement step, JsonElement value) =>
            $"{StepPath(run, step.GetProperty("activityExecutionId").GetString()!)}/value-evidence/{value.GetProperty("evidenceId").GetString()}/payload";
    }
}
