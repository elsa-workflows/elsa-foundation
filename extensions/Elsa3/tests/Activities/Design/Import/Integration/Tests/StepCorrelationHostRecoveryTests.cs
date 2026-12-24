using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa.Expressions.Core.Models;
using Elsa.Primitives.Models;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa3.Activities.Design.Import.Integration.Tests.Support;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Elsa3.Activities.Design.Import.Integration.Tests;

public sealed class StepCorrelationHostRecoveryTests
{
    private const string OrderEvent = "order.approved";
    private const string ChangeEvent = "change-identity";

    [Fact]
    public async Task Accepted_body_identity_change_preserves_old_wait_and_resumes_explicit_new_identity_wait_after_EF_host_restart()
    {
        await using var host = await Elsa3ImportHost.StartAsync();
        var collection = JsonNode.Parse(Elsa3ImportHost.Collection("script-workflow-state"))!;
        var root = collection[0]!["root"]!;
        var writer = root["activities"]![0]!.DeepClone();
        writer["script"]!["expression"]!["value"] = "setCorrelationId('new'); setWorkflowInstanceName('Changed'); return getCorrelationId();";
        var eventSource = JsonNode.Parse(Elsa3ImportHost.Collection("publish-event-waiter"))![0]!["root"]!["activities"]![0]!;
        JsonNode Wait(string id)
        {
            var node = eventSource.DeepClone();
            node["id"] = id; node["nodeId"] = id; node["name"] = id;
            return node;
        }
        var gate = Wait("change-gate");
        gate["eventName"]!["expression"]!["value"] = ChangeEvent;
        root["activities"] = new JsonArray(Marker("start"), Wait("old-wait"), gate, writer, Wait("new-wait"),
            Marker("old-continuation"), Marker("new-continuation"));
        root["connections"] = new JsonArray(Edge("start", "old-wait"), Edge("start", "change-gate"),
            Edge("change-gate", "seed"), Edge("seed", "new-wait"), Edge("old-wait", "old-continuation"),
            Edge("new-wait", "new-continuation"));
        var handle = await host.UploadCollectionJsonAsync(collection.ToJsonString());
        var (plan, _) = await host.AnalyzeAsync(handle);
        await host.SelectAsync(handle, plan, "script-workflow-state-v1");
        var applied = await host.ApplyAsync(handle, plan, "correlation-restart", "script-workflow-state-v1");
        Assert.True(applied.StatusCode == HttpStatusCode.Created, applied.Body.ToJsonString());
        var importedVersion = Elsa3ImportHost.Required(applied.Body["sources"]![0]!, "workflowVersionId");
        var converted = await host.GetJsonAsync($"design/workflows/versions/{importedVersion}");
        var state = converted["state"]!.DeepClone();
        var nodes = state["rootActivity"]!["structure"]!["payload"]!["activities"]!.AsArray();
        // Elsa 3's Event export has no mapped correlation member. Bind the module Event input explicitly
        // after conversion; the tested body is still the actual imported/lowered S-13 program.
        var expression = new ExpressionDefinition("JavaScript", "args.correlation", new TypeReference("String"),
            new Dictionary<string, ExpressionParameterBinding> { ["correlation"] = new WorkflowInstanceExpressionParameterBinding(WorkflowInstanceExpressionParameterBinding.Members.CorrelationId) },
            JsonSerializer.SerializeToElement(new { }), ExpressionCapabilityProfiles.BindingReadonlyV1);
        foreach (var node in nodes.Where(node => (string?)node!["nodeId"] is "old-wait" or "new-wait"))
            node!["inputs"]!.AsArray().Add(new JsonObject { ["referenceKey"] = "CorrelationId", ["value"] = new JsonObject
            {
                ["expressionType"] = (string?)node["nodeId"] == "old-wait" ? "Literal" : "JavaScript",
                ["value"] = (string?)node["nodeId"] == "old-wait" ? JsonValue.Create("old") : JsonSerializer.SerializeToNode(expression, new JsonSerializerOptions(JsonSerializerDefaults.Web))
            } });
        var authored = await host.PostAsync("design/workflows/definitions/submit", new JsonObject { ["name"] = "State and explicit wait correlations", ["state"] = state });
        var workflow = await host.PublishWorkflowAsync(Elsa3ImportHost.Required(authored, "version", "id"));
        var gatePublisher = await PublishSenderAsync(host, "gate", ChangeEvent);
        var unmatchedPublisher = await PublishSenderAsync(host, "unmatched", OrderEvent, "unmatched");
        var oldPublisher = await PublishSenderAsync(host, "old", OrderEvent, "old");
        var newPublisher = await PublishSenderAsync(host, "new", OrderEvent, "new");

        var id = await host.ExecuteAsync(workflow);
        await host.WaitForActiveNodeAsync(id, "old-wait");
        await host.WaitForActiveNodeAsync(id, "change-gate");
        var initial = await host.ReadRunAsync(id);
        var initialOld = Activity(initial, "old-wait", ActivityExecutionStatus.Running);
        Assert.Null(initial.Workflow!.CorrelationId);
        Assert.DoesNotContain(initial.Activities, activity => activity.AuthoredActivityId == "new-wait");
        var initialRegistrations = await ReadRegistrationsAsync(host, id);
        var oldRegistrations = AssertRegistrations(initialRegistrations, "old");
        Assert.Equal(3, initialRegistrations.Length);

        await SendAsync(host, gatePublisher);
        await host.WaitForActiveNodeAsync(id, "new-wait");
        var waiting = await host.ReadRunAsync(id);
        var oldWait = Activity(waiting, "old-wait", ActivityExecutionStatus.Running);
        var newWait = Activity(waiting, "new-wait", ActivityExecutionStatus.Running);
        Assert.Equal(initialOld.ActivityExecutionId, oldWait.ActivityExecutionId);
        Assert.NotEqual(oldWait.ActivityExecutionId, newWait.ActivityExecutionId);
        await AssertRunIdentityAsync(host, id, workflow, waiting, WorkflowExecutionStatus.Running);
        var receipt = Assert.Single(StepWorkflowStateEffects.ReadReceipts(
            Activity(waiting, "seed", ActivityExecutionStatus.Completed).Metadata));
        Assert.Contains("correlationId", receipt.Kinds);
        Assert.Contains("instanceName", receipt.Kinds);
        Assert.NotNull(oldWait.StartedAt);
        Assert.True(oldWait.StartedAt <= receipt.AcceptedAt);
        var before = await ReadRegistrationsAsync(host, id);
        Assert.Equal(4, before.Length);
        // The old wait was the only order waiter before the gate. Its two stored registrations must remain
        // identical while the just-started new wait adds its own two registrations.
        Assert.All(oldRegistrations, wait => Assert.Contains(wait, before));
        var remaining = before.Except(oldRegistrations).ToArray();
        Assert.Equal(2, remaining.Length);
        AssertRegistrations(remaining, "new");

        await using var restarted = await host.RestartAsync();
        var retained = await restarted.ReadRunAsync(id);
        await AssertRunIdentityAsync(restarted, id, workflow, retained, WorkflowExecutionStatus.Running);
        Assert.Equal(oldWait.ActivityExecutionId, Activity(retained, "old-wait", ActivityExecutionStatus.Running).ActivityExecutionId);
        Assert.Equal(newWait.ActivityExecutionId, Activity(retained, "new-wait", ActivityExecutionStatus.Running).ActivityExecutionId);
        Assert.Equal(before, await ReadRegistrationsAsync(restarted, id));

        await SendAsync(restarted, unmatchedPublisher);
        Assert.Equal(before, await ReadRegistrationsAsync(restarted, id));
        var unmatched = await restarted.ReadRunAsync(id);
        Activity(unmatched, "old-wait", ActivityExecutionStatus.Running);
        Activity(unmatched, "new-wait", ActivityExecutionStatus.Running);

        await SendAsync(restarted, oldPublisher);
        var partial = await WaitUntilAsync(restarted, id, "old-continuation");
        Assert.Equal(oldWait.ActivityExecutionId, Activity(partial, "old-wait", ActivityExecutionStatus.Completed).ActivityExecutionId);
        Assert.Equal(newWait.ActivityExecutionId, Activity(partial, "new-wait", ActivityExecutionStatus.Running).ActivityExecutionId);
        Assert.DoesNotContain(partial.Activities, activity => activity.AuthoredActivityId == "new-continuation");
        Assert.Equal(remaining, await ReadRegistrationsAsync(restarted, id));

        await SendAsync(restarted, oldPublisher);
        Assert.Equal(remaining, await ReadRegistrationsAsync(restarted, id));
        var afterDuplicate = await restarted.ReadRunAsync(id);
        Activity(afterDuplicate, "old-continuation", ActivityExecutionStatus.Completed);
        Activity(afterDuplicate, "new-wait", ActivityExecutionStatus.Running);

        await SendAsync(restarted, newPublisher);
        var completed = await restarted.WaitForSettledAsync(id);
        await AssertRunIdentityAsync(restarted, id, workflow, completed, WorkflowExecutionStatus.Completed);
        Assert.Equal(oldWait.ActivityExecutionId, Activity(completed, "old-wait", ActivityExecutionStatus.Completed).ActivityExecutionId);
        Assert.Equal(newWait.ActivityExecutionId, Activity(completed, "new-wait", ActivityExecutionStatus.Completed).ActivityExecutionId);
        Activity(completed, "old-continuation", ActivityExecutionStatus.Completed);
        Activity(completed, "new-continuation", ActivityExecutionStatus.Completed);
        Assert.Empty(await ReadRegistrationsAsync(restarted, id));

        await SendAsync(restarted, newPublisher);
        var terminal = await restarted.ReadRunAsync(id);
        Assert.Equal(completed.Workflow!.CompletedAt, terminal.Workflow!.CompletedAt);
        Assert.Equal(CommittedActivityFacts(completed), CommittedActivityFacts(terminal));
        Assert.Empty(await ReadRegistrationsAsync(restarted, id));
    }

    private static JsonObject Marker(string id) => new()
    {
        ["id"] = id, ["nodeId"] = id, ["name"] = id, ["type"] = "Elsa.WriteLine", ["version"] = 1,
        ["text"] = Literal("String", id)
    };

    private static JsonObject Edge(string from, string to) => new()
    {
        ["source"] = new JsonObject { ["activity"] = from, ["port"] = "Done" },
        ["target"] = new JsonObject { ["activity"] = to, ["port"] = "In" }
    };

    private static JsonObject Literal(string type, string value) => new()
    {
        ["typeName"] = type,
        ["expression"] = new JsonObject { ["type"] = "Literal", ["value"] = value }
    };

    private static async Task<PublishedWorkflow> PublishSenderAsync(Elsa3ImportHost host, string sender, string eventName,
        string? correlation = null)
    {
        var definition = $"correlation-sender-{sender}";
        var version = $"{definition}-v1";
        var publisher = JsonNode.Parse(Elsa3ImportHost.Collection("publish-event-publisher-payload"))![0]!.DeepClone();
        publisher["id"] = version;
        publisher["definitionId"] = definition;
        publisher["name"] = definition;
        var step = publisher["root"]!["activities"]![0]!;
        step["eventName"] = Literal("String", eventName);
        if (correlation is not null)
            step["correlationId"] = Literal("String", correlation);
        var handle = await host.UploadCollectionJsonAsync(new JsonArray(publisher).ToJsonString());
        var (plan, _) = await host.AnalyzeAsync(handle);
        await host.SelectAsync(handle, plan, version);
        var applied = await host.ApplyAsync(handle, plan, definition, version);
        Assert.True(applied.StatusCode == HttpStatusCode.Created, applied.Body.ToJsonString());
        return await host.PublishWorkflowAsync(Elsa3ImportHost.Required(applied.Body["sources"]![0]!, "workflowVersionId"));
    }

    private static async Task SendAsync(Elsa3ImportHost host, PublishedWorkflow publisher)
    {
        var run = await host.RunAsync(publisher);
        Assert.True(run.Workflow?.Status == WorkflowExecutionStatus.Completed, run.Describe());
    }

    private static ActivityExecutionInspectionSummaryProjection Activity(RunState run, string node, ActivityExecutionStatus status)
    {
        var activity = Assert.Single(run.Activities, entry => entry.AuthoredActivityId == node);
        Assert.Equal(status, activity.Status);
        return activity;
    }

    private static IEnumerable<(string Id, ActivityExecutionStatus Status, string? Checkpoint, DateTimeOffset? EndedAt)>
        CommittedActivityFacts(RunState run) => run.Activities.OrderBy(activity => activity.ActivityExecutionId, StringComparer.Ordinal)
            .Select(activity => (activity.ActivityExecutionId, activity.Status, activity.LastCheckpointId, activity.CompletedAt));

    private static async Task AssertRunIdentityAsync(Elsa3ImportHost host, string id, PublishedWorkflow published, RunState run,
        WorkflowExecutionStatus status)
    {
        Assert.NotNull(run.Workflow);
        Assert.Equal(status, run.Workflow.Status);
        Assert.Equal(id, run.Workflow.WorkflowExecutionId);
        Assert.Equal(published.ArtifactId, run.Workflow.PinnedExecutable.ArtifactId);
        Assert.Equal(published.VersionId, run.Workflow.PinnedExecutable.DefinitionVersionId);
        Assert.Equal("new", run.Workflow.CorrelationId);
        var details = await host.GetJsonAsync($"runtime/workflows/instances/{id}");
        Assert.Equal(published.SourceReferenceId, (string?)details["instance"]!["sourceReferenceId"]);
        Assert.Equal("Changed", (string?)details["instance"]!["instanceName"]);
    }

    private sealed record Registration(string Wait, string Key);

    private static async Task<Registration[]> ReadRegistrationsAsync(Elsa3ImportHost host, string id)
    {
        // Read the Actor store's committed Event subscriptions. Their keys and wait identifiers are independent
        // of the current run correlation. The read-only connection never participates in admission or recovery.
        await using var connection = new SqliteConnection($"Data Source={host.ActorDatabase};Mode=ReadOnly;Pooling=False");
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT subscription."Wait", subscription."Key"
            FROM "Instances" actor JOIN "Subscriptions" subscription
                ON subscription."Instance" = actor."Id" AND subscription."Partition" = actor."Partition"
            WHERE actor."FoundationReference" = $run AND actor."FoundationTenant" = $tenant
            ORDER BY subscription."Wait", subscription."Key"
            """;
        command.Parameters.AddWithValue("$run", id);
        command.Parameters.AddWithValue("$tenant", Elsa3ImportHost.TenantId);
        await using var rows = await command.ExecuteReaderAsync();
        var result = new List<Registration>();
        while (await rows.ReadAsync())
            result.Add(new(rows.GetString(0), rows.GetString(1)));
        return result.ToArray();
    }

    private static Registration[] AssertRegistrations(IEnumerable<Registration> registrations, string correlation)
    {
        var scoped = Convert.ToHexStringLower(SHA256.HashData(
            Encoding.UTF8.GetBytes(FormattableString.Invariant($"{OrderEvent.Length}:{OrderEvent}{correlation}"))));
        var prefix = Elsa3ImportHost.TenantId + "_";
        var broadcast = Assert.Single(registrations, wait => wait.Key == prefix + "event:" + OrderEvent);
        var correlated = Assert.Single(registrations, wait => wait.Key == prefix + "event-correlation:" + scoped);
        // The Event module registers two waits for this frame. The former Native twin attached an alias to one wait id.
        Assert.NotEqual(broadcast.Wait, correlated.Wait);
        return [broadcast, correlated];
    }

    private static async Task<RunState> WaitUntilAsync(Elsa3ImportHost host, string id, string node)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        while (true)
        {
            var run = await host.ReadRunAsync(id);
            if (run.Activities.Any(activity => activity.AuthoredActivityId == node && activity.Status == ActivityExecutionStatus.Completed))
                return run;
            Assert.True(run.Workflow?.Status == WorkflowExecutionStatus.Running, run.Describe());
            await Task.Delay(100, deadline.Token);
        }
    }
}
