using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Elsa.Workbench.Tests;
using Npgsql;
using Xunit;

namespace Elsa.Persistence.EntityFrameworkCore.SharedResources.Tests;

[Collection(PostgreSqlTargetFixture.CollectionName)]
public sealed class SharedPersistenceJourneyTests(PostgreSqlTargetFixture targets)
{
    [SkippableFact]
    public async Task Shared_resource_preserves_reusable_activity_published_workflow_and_execution_after_restart()
    {
        Skip.IfNot(targets.IsAvailable, targets.SkipReason ?? "Docker/PostgreSQL unavailable.");

        await using var host = new SharedPersistenceHostFixture(targets, EnginePostgreSql(SharedPersistenceHostFixture.PrimaryResourceSettings()));
        await host.StartAsync();
        var journey = await PublishAndExecuteAsync(host.Process.Client);
        var client = host.Process.Client;
        var (marker, reusable, versionId, executionId, _, _) = journey;

        await host.RestartAsync();
        client = host.Process.Client;
        await SignInAsync(client);
        var persisted = await GetAsync(client, $"runtime/workflows/instances/{executionId}");
        AssertCompletedRun(persisted, journey);
        var persistedVersion = await GetAsync(client, $"design/workflows/versions/{versionId}");
        Assert.NotNull(persistedVersion);
        var activityCatalog = await GetAsync(client, $"design/activities/definitions?search={Uri.EscapeDataString(marker)}");
        Assert.Contains(activityCatalog["items"]!.AsArray(), item =>
            StringComparer.Ordinal.Equals((string?)item?["definition"]?["definitionId"], reusable.DefinitionId) &&
            StringComparer.Ordinal.Equals((string?)item?["definition"]?["headVersionId"], reusable.VersionId));

        await using var primary = new NpgsqlConnection(targets.PrimaryConnectionString);
        await primary.OpenAsync();
        foreach (var table in new[]
                 {
                     "elsa_activity_definitions",
                     "elsa_workflow_definitions_v2",
                     "elsa_publication_records"
                 })
        {
            await using var count = primary.CreateCommand();
            count.CommandText = $"SELECT COUNT(*) FROM \"{table}\"";
            Assert.True((long)(await count.ExecuteScalarAsync())! > 0, $"{table} has no persisted rows on the shared target.");
        }
        await AssertRunRowAsync(targets.EngineConnectionString, executionId);
        foreach (var history in new[]
                 {
                     "__EFMigrationsHistory_ElsaActivitiesDesign",
                     "__EFMigrationsHistory_ElsaDecisions",
                     "__EFMigrationsHistory_ElsaWorkflowsDesign",
                     "__EFMigrationsHistory_ElsaPublishingSnapshotReview",
                     "__EFMigrationsHistory_ElsaRuntime"
                 })
        {
            await using var count = primary.CreateCommand();
            count.CommandText = $"SELECT COUNT(*) FROM \"{history}\"";
            Assert.True((long)(await count.ExecuteScalarAsync())! > 0, $"{history} has no migration row on the shared target.");
        }

        var listed = await host.RunToolingAsync("list");
        AssertTooling(listed, 0, targets);
        Assert.Contains("5 module(s).", listed.Output, StringComparison.Ordinal);
        foreach (var module in new[] { "Activities.Design", "Decisions", "Workflows.Design", "Workflows.Publishing", "Workflows.Runtime" })
            Assert.Contains(module, listed.Output, StringComparison.Ordinal);

        var unscoped = await host.RunToolingAsync("list", selectResource: false);
        AssertTooling(unscoped, 0, targets);
        Assert.Contains("Identity.Iam", unscoped.Output, StringComparison.Ordinal);
        Assert.Contains("RootDefault", unscoped.Output, StringComparison.Ordinal);

        var validated = await host.RunToolingAsync("validate");
        AssertTooling(validated, 0, targets);
        Assert.Contains("No pending migrations.", validated.Output, StringComparison.Ordinal);
        Assert.Contains("Target verification: matched", validated.Output, StringComparison.Ordinal);

        var wrongTarget = await host.RunToolingAsync("validate", targets.DiagnosticsConnectionString);
        AssertTooling(wrongTarget, 3, targets);
        Assert.Contains("connection-target-mismatch", wrongTarget.Output, StringComparison.Ordinal);

        await using var diagnostics = new NpgsqlConnection(targets.DiagnosticsConnectionString);
        await diagnostics.OpenAsync();
        await using var check = diagnostics.CreateCommand();
        check.CommandText = "SELECT COUNT(*) FROM pg_catalog.pg_tables WHERE schemaname = 'public' AND tablename IN ('__EFMigrationsHistory_ElsaRuntime', '__EFMigrationsHistory_ElsaWorkflowsDesign', '__EFMigrationsHistory_ElsaActivitiesDesign', '__EFMigrationsHistory_ElsaPublishingSnapshotReview', 'elsa_activity_definitions', 'elsa_workflow_definitions_v2', 'elsa_publication_records', 'elsa_engine_actor_list')";
        Assert.Equal(0L, await check.ExecuteScalarAsync());
    }

    private static async Task<WorkflowJourney> PublishAndExecuteAsync(HttpClient client)
    {
        await SignInAsync(client);
        var writeLineId = await ActivityVersionIdAsync(client, "Elsa.WriteLine");
        var sequenceId = await ActivityVersionIdAsync(client, "Elsa.Sequence");
        var marker = $"shared-resource-{Guid.NewGuid():N}";
        var reusable = await PublishReusableActivityAsync(client, marker, sequenceId, writeLineId);
        var versionId = await SubmitAsync(client, marker, ActivityNode(reusable.VersionId));
        var published = await PostAsync(client, $"publishing/workflows/{versionId}/publish", new { });
        var artifactId = Required(published, "artifactId");
        var sourceReferenceId = Required(published, "sourceReferenceId");
        var started = await PostAsync(client, $"runtime/workflows/executables/{artifactId}/execute",
            new { sourceReferenceId });
        var executionId = Required(started, "workflowExecutionId");
        var journey = new WorkflowJourney(marker, reusable, versionId, executionId, artifactId, sourceReferenceId);
        var completed = await WaitForRunAsync(client, executionId, requireTerminal: true);
        AssertCompletedRun(completed, journey);
        var activityPage = await GetAsync(client, $"runtime/workflows/instances/{executionId}/activity-executions?limit=50");
        Assert.Contains(activityPage["items"]!.AsArray(), item =>
            StringComparer.OrdinalIgnoreCase.Equals((string?)item?["execution"]?["activityType"], reusable.TypeKey) &&
            (string?)item?["execution"]?["status"] is "Completed" or "Finished");
        return journey;
    }

    [SkippableFact]
    public async Task Restored_version_can_replace_the_published_one_which_can_then_be_deleted()
    {
        Skip.IfNot(targets.IsAvailable, targets.SkipReason ?? "Docker/PostgreSQL unavailable.");
        await using var host = new SharedPersistenceHostFixture(targets, EnginePostgreSql(SharedPersistenceHostFixture.PrimaryResourceSettings()));
        await host.StartAsync();
        var client = host.Process.Client;
        await SignInAsync(client);
        // The run waits, so it still needs the version it started from.
        var delayId = await ActivityVersionIdAsync(client, "Elsa.Delay");
        var old = await SubmitAsync(client, $"versions-{Guid.NewGuid():N}", ActivityNode(delayId, "01:00:00", "Duration"));
        var published = await PostAsync(client, $"publishing/workflows/{old}/publish", new { });
        var started = await PostAsync(client, $"runtime/workflows/executables/{Required(published, "artifactId")}/execute",
            new { sourceReferenceId = Required(published, "sourceReferenceId") });
        Assert.Equal("Accepted", Required(started, "commandDispatchStatus"));
        var executionId = Required(started, "workflowExecutionId");
        var running = (await WaitForRunAsync(client, executionId, requireTerminal: false))["instance"];
        Assert.Equal("Running", Required(running, "status"));
        Assert.Equal(executionId, Required(running, "workflowExecutionId"));
        Assert.Equal(old, Required(running, "definitionVersionId"));
        Assert.Equal(Required(published, "artifactId"), Required(running, "artifactId"));
        Assert.Equal(Required(published, "sourceReferenceId"), Required(running, "sourceReferenceId"));
        await AssertRefusedAsync("latest version");

        var definitionId = Required(await GetAsync(client, $"design/workflows/versions/{old}"), "definition", "id");
        await PostAsync(client, "design/workflows/versions/ingest",
            new { definitionId, state = WorkflowState(ActivityNode(delayId, "02:00:00", "Duration")) });
        await AssertRefusedAsync("is published");

        var restored = await PostAsync(client, $"design/workflows/versions/{old}/restore", new { });
        Assert.Equal("3.0.0", Required(restored, "version"));

        await PostAsync(client, $"publishing/workflows/{Required(restored, "id")}/publish", new { });
        await AssertRefusedAsync("runs that are not finished");

        await PostAsync(client, $"runtime/workflows/instances/{executionId}/cancel", new { });
        var cancelled = await WaitForRunAsync(client, executionId, requireTerminal: true);
        Assert.Equal("Cancelled", Required(cancelled, "instance", "status"));
        using var deleted = await client.DeleteAsync($"design/workflows/versions/{old}");
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        using var gone = await client.GetAsync($"design/workflows/versions/{old}");
        Assert.Equal(HttpStatusCode.NotFound, gone.StatusCode);

        async Task AssertRefusedAsync(string reason)
        {
            using var response = await client.DeleteAsync($"design/workflows/versions/{old}");
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            var problem = await response.Content.ReadFromJsonAsync<JsonNode>();
            Assert.Contains(reason, (string?)problem!["errors"]!["generalErrors"]![0], StringComparison.Ordinal);
        }
    }

    [SkippableFact]
    public async Task An_accepted_start_protects_its_version_before_the_first_turn_commits()
    {
        Skip.IfNot(targets.IsAvailable, targets.SkipReason ?? "Docker/PostgreSQL unavailable.");
        await using var host = new SharedPersistenceHostFixture(targets, EnginePostgreSql(SharedPersistenceHostFixture.PrimaryResourceSettings()));
        await host.StartAsync();
        var client = host.Process.Client;
        await SignInAsync(client);
        var delayId = await ActivityVersionIdAsync(client, "Elsa.Delay");
        var old = await SubmitAsync(client, $"pending-{Guid.NewGuid():N}", ActivityNode(delayId, "01:00:00", "Duration"));
        var original = await PostAsync(client, $"publishing/workflows/{old}/publish", new { });
        var definitionId = Required(await GetAsync(client, $"design/workflows/versions/{old}"), "definition", "id");
        await SaveOtherVersionAsync();
        var restored = Required(await PostAsync(client, $"design/workflows/versions/{old}/restore", new { }), "id");
        var published = await PostAsync(client, $"publishing/workflows/{restored}/publish", new { });
        Assert.Equal(Required(original, "artifactId"), Required(published, "artifactId"));

        // Admission writes the birth and creator in a separate database from Publishing. Block only
        // the first turn's list write, leaving both the admission and the guard's reads free to finish.
        await using var connection = new NpgsqlConnection(targets.EngineConnectionString);
        await connection.OpenAsync();
        await using var barrier = await connection.BeginTransactionAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "LOCK TABLE elsa_engine_actor_list IN SHARE MODE";
        await command.ExecuteNonQueryAsync();

        var started = await PostAsync(client, $"runtime/workflows/executables/{Required(published, "artifactId")}/execute",
            new { sourceReferenceId = Required(published, "sourceReferenceId") });
        Assert.Equal("Accepted", Required(started, "commandDispatchStatus"));
        var executionId = Required(started, "workflowExecutionId");
        var replacement = await SaveOtherVersionAsync();
        await PostAsync(client, $"publishing/workflows/{replacement}/publish", new { });
        using var pending = await client.GetAsync($"runtime/workflows/instances/{executionId}");
        Assert.Equal(HttpStatusCode.NotFound, pending.StatusCode);
        // Same executable, different publication. Only the version selected at admission is in use.
        using var unrelated = await client.DeleteAsync($"design/workflows/versions/{old}");
        Assert.Equal(HttpStatusCode.NoContent, unrelated.StatusCode);
        await AssertInUseAsync();
        await barrier.RollbackAsync();

        var running = (await WaitForRunAsync(client, executionId, requireTerminal: false))["instance"];
        Assert.Equal("Running", Required(running, "status"));
        Assert.Equal(restored, Required(running, "definitionVersionId"));
        Assert.Equal(Required(published, "sourceReferenceId"), Required(running, "sourceReferenceId"));
        await AssertInUseAsync();
        await PostAsync(client, $"runtime/workflows/instances/{executionId}/cancel", new { });
        Assert.Equal("Cancelled", Required(await WaitForRunAsync(client, executionId, requireTerminal: true), "instance", "status"));
        using var deleted = await client.DeleteAsync($"design/workflows/versions/{restored}");
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);

        async Task<string> SaveOtherVersionAsync() => Required(await PostAsync(client, "design/workflows/versions/ingest",
            new { definitionId, state = WorkflowState(ActivityNode(delayId, "02:00:00", "Duration")) }), "id");

        async Task AssertInUseAsync()
        {
            using var response = await client.DeleteAsync($"design/workflows/versions/{restored}");
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            var problem = await response.Content.ReadFromJsonAsync<JsonNode>();
            Assert.Contains("runs that are not finished", (string?)problem!["errors"]!["generalErrors"]![0], StringComparison.Ordinal);
        }
    }

    [SkippableFact]
    public async Task Separate_diagnostics_resource_keeps_representative_workflow_on_primary_after_restart()
    {
        Skip.IfNot(targets.IsAvailable, targets.SkipReason ?? "Docker/PostgreSQL unavailable.");
        await using var host = new SharedPersistenceHostFixture(targets,
            EnginePostgreSql(SharedPersistenceHostFixture.DiagnosticsResourceSettings()),
            SharedPersistenceHostFixture.RemoveLegacyDiagnosticsTargets);
        await host.StartAsync();
        var journey = await PublishAndExecuteAsync(host.Process.Client);
        Assert.True(await HasActivityAsync(targets.PrimaryConnectionString, journey.Marker));
        Assert.False(await HasTableAsync(targets.DiagnosticsConnectionString, "elsa_activity_definitions"));

        await host.RestartAsync();
        var client = host.Process.Client;
        await SignInAsync(client);
        var execution = await GetAsync(client, $"runtime/workflows/instances/{journey.ExecutionId}");
        AssertCompletedRun(execution, journey);
        await AssertRunRowAsync(targets.EngineConnectionString, journey.ExecutionId);
        Assert.NotNull(await GetAsync(client, $"design/workflows/versions/{journey.VersionId}"));
        Assert.True(await HasActivityAsync(targets.PrimaryConnectionString, journey.Marker));
        Assert.False(await HasTableAsync(targets.DiagnosticsConnectionString, "elsa_engine_actor_list"));
    }

    [SkippableFact]
    public async Task An_engine_on_SQLite_requires_a_restart_to_change_the_active_named_resource()
    {
        Skip.IfNot(targets.IsAvailable, targets.SkipReason ?? "Docker/PostgreSQL unavailable.");
        var (firstConnection, secondConnection) = await targets.CreateIsolatedTargetsAsync();
        var settings = SharedPersistenceHostFixture.PrimaryResourceSettings()
            .Where(pair => !pair.Key.StartsWith("Elsa:Persistence:Resources:primary:", StringComparison.Ordinal))
            .ToDictionary(pair => pair.Key, pair => pair.Value);
        settings["ConnectionStrings:ReloadFirst"] = firstConnection;
        settings["ConnectionStrings:ReloadSecond"] = secondConnection;
        settings["DOTNET_USE_POLLING_FILE_WATCHER"] = "true";
        var shell = WorkbenchShell.Development with { Settings = settings };
        await using var host = await WorkbenchProcess.StartAsync(shell, directory =>
        {
            DeclareNamedResources(Path.Combine(directory, "appsettings.json"));
            WorkbenchConfigurationFile.PrepareReloadObservation(directory);
        });
        var initialGeneration = await ReadinessGenerationAsync(host.Client);
        const string history = "__EFMigrationsHistory_ElsaActivitiesDesign";
        Assert.True(await HasTableAsync(firstConnection, history));
        Assert.False(await HasTableAsync(secondConnection, history));

        await WorkbenchConfigurationFile.WriteAndAssertBlueprintValueAsync(host, Path.Combine(host.ContentRoot, "shells.json"),
            root => WorkbenchConfigurationFile.SetValue(root,
                ["CShells", "Shells", "default", "Configuration", "Elsa", "Persistence", "DefaultResource"], "candidate"),
            "Elsa:Persistence:DefaultResource", "candidate");
        var refused = await ReloadAsync(host);
        Assert.True((bool?)refused["success"] is false);
        Assert.Null(refused["newShell"]);
        Assert.NotNull(refused["error"]);
        var refusal = refused.ToJsonString();
        Assert.True(refusal.Contains("requires a host restart", StringComparison.OrdinalIgnoreCase),
            "The reload did not report the active engine host restart requirement.");
        Assert.DoesNotContain(firstConnection, refusal, StringComparison.Ordinal);
        Assert.DoesNotContain(secondConnection, refusal, StringComparison.Ordinal);
        Assert.DoesNotContain(PostgreSqlTargetFixture.SyntheticPassword, refusal, StringComparison.Ordinal);
        Assert.Equal(initialGeneration, await ReadinessGenerationAsync(host.Client));

        await SignInAsync(host.Client);
        var sequenceId = await ActivityVersionIdAsync(host.Client, "Elsa.Sequence");
        var writeLineId = await ActivityVersionIdAsync(host.Client, "Elsa.WriteLine");
        var marker = $"reload-target-{Guid.NewGuid():N}";
        var published = await PublishReusableActivityAsync(host.Client, marker, sequenceId, writeLineId);
        Assert.True(await HasActivityAsync(firstConnection, marker));
        Assert.False(await HasTableAsync(secondConnection, history));
        var catalog = await GetAsync(host.Client, $"design/activities/definitions?search={Uri.EscapeDataString(marker)}");
        Assert.Contains(catalog["items"]!.AsArray(), item =>
            StringComparer.Ordinal.Equals((string?)item?["definition"]?["definitionId"], published.DefinitionId));
    }

    private static void DeclareNamedResources(string appsettings)
    {
        var root = JsonNode.Parse(File.ReadAllText(appsettings))!;
        root["Elsa"]!["Persistence"]!["Resources"] = new JsonObject
        {
            ["primary"] = new JsonObject { ["Provider"] = "PostgreSql", ["ConnectionName"] = "ReloadFirst" },
            ["candidate"] = new JsonObject { ["Provider"] = "PostgreSql", ["ConnectionName"] = "ReloadSecond" }
        };
        File.WriteAllText(appsettings, root.ToJsonString());
    }

    private static async Task<JsonNode> ReloadAsync(WorkbenchProcess host)
    {
        using var response = await host.ManagementClient.PostAsync("/_admin/shells/reload/default", null);
        Assert.True(response.IsSuccessStatusCode, $"Shell reload returned {(int)response.StatusCode}.");
        return (await response.Content.ReadFromJsonAsync<JsonNode>())!;
    }

    private static async Task<int> ReadinessGenerationAsync(HttpClient client) =>
        (int)(await GetAsync(client, "health/ready"))["generation"]!;

    private static async Task<bool> HasTableAsync(string connectionString, string table)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT EXISTS (SELECT 1 FROM pg_catalog.pg_tables WHERE schemaname = 'public' AND tablename = @table)";
        command.Parameters.AddWithValue("table", table);
        return (bool)(await command.ExecuteScalarAsync())!;
    }

    private static async Task<bool> HasActivityAsync(string connectionString, string displayName)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT EXISTS (SELECT 1 FROM \"elsa_activity_definitions\" WHERE \"DisplayName\" = @name)";
        command.Parameters.AddWithValue("name", displayName);
        return (bool)(await command.ExecuteScalarAsync())!;
    }

    private static void AssertTooling(ToolingRun run, int expectedExitCode, PostgreSqlTargetFixture targets)
    {
        Assert.False(run.Output.Contains(targets.PrimaryConnectionString, StringComparison.Ordinal) ||
                     run.Output.Contains(targets.DiagnosticsConnectionString, StringComparison.Ordinal) ||
                     run.Output.Contains(PostgreSqlTargetFixture.SyntheticPassword, StringComparison.Ordinal),
            "The tooling response exposed a connection value.");
        var safeOutput = run.Output.Replace(targets.PrimaryConnectionString, "<primary>", StringComparison.Ordinal)
            .Replace(targets.DiagnosticsConnectionString, "<diagnostics>", StringComparison.Ordinal);
        Assert.True(run.ExitCode == expectedExitCode, safeOutput);
    }

    private static async Task<string> SubmitAsync(HttpClient client, string name, object rootActivity)
    {
        var submitted = await PostAsync(client, "design/workflows/definitions/submit", new
        {
            name,
            description = "Shared persistence resource restart proof",
            state = WorkflowState(rootActivity)
        });
        return Required(submitted, "version", "id");
    }

    private static object WorkflowState(object rootActivity) => new
    {
        variables = Array.Empty<object>(),
        inputs = Array.Empty<object>(),
        outputs = Array.Empty<object>(),
        workflowActivityOptions = (object?)null,
        strategyOptions = (object?)null,
        rootActivity
    };

    private static object ActivityNode(string versionId, string? text = null, string input = "text") => new
    {
        nodeId = "root",
        activityVersionId = versionId,
        inputs = text is null ? Array.Empty<object>() : new object[]
        {
            new
            {
                referenceKey = input,
                value = new { value = text, expressionType = "Literal" },
                autoEvaluate = (object?)null,
                evaluatorType = (object?)null,
                storageDriverType = (object?)null,
                isSensitive = (object?)null
            }
        },
        outputs = Array.Empty<object>()
    };

    private static async Task<ReusablePublication> PublishReusableActivityAsync(
        HttpClient client, string marker, string sequenceId, string writeLineId)
    {
        var manifest = new
        {
            variables = Array.Empty<object>(),
            rootActivity = new
            {
                nodeId = "graph-root",
                activityVersionId = sequenceId,
                inputs = Array.Empty<object>(),
                outputs = Array.Empty<object>(),
                structure = new
                {
                    kind = "elsa.sequence.structure",
                    schemaVersion = "1.0.0",
                    payload = new { activities = new[] { ActivityNode(writeLineId, marker) } }
                }
            },
            outputMappings = Array.Empty<object>()
        };
        var created = await PostAsync(client, "design/activities/definitions", new
        {
            category = "QaReusable",
            displayName = marker,
            description = "Shared persistence resource restart proof",
            provider = new { providerKey = "elsa.activity-graph", schemaVersion = "1", payload = manifest },
            contract = new
            {
                contractSchemaVersion = "1",
                inputs = Array.Empty<object>(),
                outputs = Array.Empty<object>(),
                outcomes = new[] { new { referenceKey = "done", name = "Done", isEmitted = true } }
            },
            layout = Array.Empty<object>()
        });
        var draftId = Required(created, "draft", "draftId");
        var revision = (long)created["draft"]!["revision"]!;
        var preflight = await PostAsync(client, $"design/activities/drafts/{draftId}/publication-preflight",
            new { expectedDraftRevision = revision, expectedDefinitionHeadVersionId = (string?)null });
        Assert.True((bool)preflight["isPublishable"]!);
        var published = await PostAsync(client, $"design/activities/drafts/{draftId}/publish", new
        {
            expectedDraftRevision = (long)preflight["draftRevision"]!,
            expectedDefinitionHeadVersionId = (string?)preflight["definitionHeadVersionId"],
            version = Required(preflight, "reviewedVersion"),
            reviewToken = Required(preflight, "reviewToken"),
            idempotencyKey = Guid.NewGuid().ToString()
        });
        Assert.Equal("Applied", (string?)published["status"]);
        return new ReusablePublication(
            Required(created, "definition", "definitionId"),
            Required(created, "definition", "activityTypeKey"),
            Required(published, "outcome", "definitionVersionId"));
    }

    private static async Task SignInAsync(HttpClient client)
    {
        await PostAsync(client, "_elsa/identity/login", new { username = "admin", password = "Password123!" });
    }

    private static async Task<string> ActivityVersionIdAsync(HttpClient client, string typeKey)
    {
        var catalog = await GetAsync(client, $"design/activities/definitions?search={Uri.EscapeDataString(typeKey)}");
        var item = catalog["items"]?.AsArray().FirstOrDefault(x =>
            StringComparer.Ordinal.Equals((string?)x?["definition"]?["activityTypeKey"], typeKey));
        return Required(item, "definition", "headVersionId");
    }

    private static async Task<JsonNode> WaitForRunAsync(HttpClient client, string executionId, bool requireTerminal)
    {
        var path = $"runtime/workflows/instances/{executionId}";
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var token = deadline.Token;
        try
        {
            while (true)
            {
                using var response = await client.GetAsync(path, token);
                // Accepted engine ingress can precede the first committed turn.
                if (response.StatusCode != HttpStatusCode.NotFound)
                {
                    Assert.True(response.IsSuccessStatusCode, $"GET {path} returned {(int)response.StatusCode}.");
                    var result = (await response.Content.ReadFromJsonAsync<JsonNode>(cancellationToken: token))!;
                    if (!requireTerminal || (string?)result["instance"]?["status"] is "Completed" or "Finished" or "Faulted" or "Cancelled")
                        return result;
                }
                await Task.Delay(250, token);
            }
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested)
        {
            var expected = requireTerminal ? "reach a terminal state" : "become visible";
            throw new TimeoutException($"The shared-resource workflow '{executionId}' did not {expected}.");
        }
    }

    private IReadOnlyDictionary<string, string> EnginePostgreSql(IReadOnlyDictionary<string, string> settings) => new Dictionary<string, string>(settings)
    {
        ["CShells:Shells:default:Features:WorkflowsRuntimeHosting:Provider"] = "PostgreSql",
        ["CShells:Shells:default:Features:WorkflowsRuntimeHosting:ConnectionString"] = targets.EngineConnectionString
    };

    private static void AssertCompletedRun(JsonNode details, WorkflowJourney journey)
    {
        var instance = details["instance"];
        Assert.Contains((string?)instance?["status"], new[] { "Completed", "Finished" });
        Assert.Equal(journey.ExecutionId, Required(instance, "workflowExecutionId"));
        Assert.Equal(journey.ArtifactId, Required(instance, "artifactId"));
        Assert.Equal(journey.VersionId, Required(instance, "definitionVersionId"));
        Assert.Equal(journey.SourceReferenceId, Required(instance, "sourceReferenceId"));
    }

    private static async Task AssertRunRowAsync(string connectionString, string executionId)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT count(*) FROM "elsa_engine_actor_list"
            WHERE "Tenant" = 'default' AND "Reference" = @reference
              AND "EndedAt" IS NOT NULL AND "TerminalRevision" > 0
            """;
        command.Parameters.AddWithValue("reference", executionId);
        Assert.Equal(1L, await command.ExecuteScalarAsync());
    }

    private static async Task<JsonNode> GetAsync(HttpClient client, string path)
    {
        using var response = await client.GetAsync(path);
        Assert.True(response.IsSuccessStatusCode, $"GET {path} returned {(int)response.StatusCode}.");
        return (await response.Content.ReadFromJsonAsync<JsonNode>())!;
    }

    private static async Task<JsonNode> PostAsync(HttpClient client, string path, object body)
    {
        using var response = await client.PostAsJsonAsync(path, body);
        Assert.True(response.IsSuccessStatusCode, $"POST {path} returned {(int)response.StatusCode}.");
        return (await response.Content.ReadFromJsonAsync<JsonNode>())!;
    }

    private static string Required(JsonNode? node, params string[] path)
    {
        foreach (var segment in path)
            node = node?[segment];
        return (string?)node ?? throw new InvalidOperationException($"Response lacks {string.Join('.', path)}.");
    }

    private sealed record ReusablePublication(string DefinitionId, string TypeKey, string VersionId);
    private sealed record WorkflowJourney(string Marker, ReusablePublication Reusable, string VersionId, string ExecutionId,
        string ArtifactId, string SourceReferenceId);
}
