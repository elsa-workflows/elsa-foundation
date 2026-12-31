using System.Net;
using System.Text.Json.Nodes;
using Elsa.Activities.Design.Persistence.Core.Stores;
using Elsa.Workflows.Design.Persistence.Core.Stores;
using Elsa3.Activities.Design.Import.Integration.Tests.Support;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Elsa3.Activities.Design.Import.Integration.Tests;

public sealed class ImportDraftLayoutAndConflictTests
{
    private const string CollectionsRoute = "migration/elsa3/reusable-activities/collections";

    [Fact]
    public async Task Apply_drafts_preserves_exported_positions_for_workflows_and_reusable_bodies()
    {
        await using var host = await Elsa3ImportHost.StartAsync();
        var collection = JsonNode.Parse(Elsa3ImportHost.Collection("reusable-reads-input", "caller-passes-input"))!.AsArray();
        var reusable = Definition(collection, "input-reader-v1");
        var caller = Definition(collection, "input-caller-v1");

        SetPosition(reusable, "input-reader-root", 12.5, -4.25);
        SetPosition(reusable, "decide", 255.75, 38.5);
        SetPosition(reusable, "approved", 800.25, 16.5);
        SetPosition(reusable, "rejected", -120.5, 0);
        SetPosition(caller, "input-caller-root", -8.5, 4.25);
        SetPosition(caller, "call", 340.75, 22.5);
        SetPosition(caller, "on-approved", 90.5, -30.25);
        SetPosition(caller, "on-rejected", 510.25, 0.5);
        RemovePosition(caller, "on-approved");

        var applied = await ApplyDraftsAsync(host, collection, "layout-import", "input-reader-v1", "input-caller-v1");

        Assert.Equal(HttpStatusCode.Created, applied.StatusCode);
        var sources = applied.Body["sources"]!.AsArray().ToDictionary(
            source => Elsa3ImportHost.Required(source, "sourceVersionId"),
            source => source!);
        var reusableSource = sources["input-reader-v1"];
        var reusableLayout = await host.ReadAsync(services => services.GetRequiredService<IActivityDefinitionLayoutStore>()
            .FindDraftLayoutAsync(Elsa3ImportHost.Required(reusableSource, "activityDraftId")));
        Assert.NotNull(reusableLayout);
        AssertLayout(reusableLayout.Records.Select(record => (
            record.NodeId,
            record.Data.GetProperty("x").GetDouble(),
            record.Data.GetProperty("y").GetDouble())), new Dictionary<string, (double X, double Y)>
        {
            ["input-reader-root"] = (12.5, -4.25),
            ["decide"] = (255.75, 38.5),
            ["approved"] = (800.25, 16.5),
            ["rejected"] = (-120.5, 0)
        });

        var callerLayout = await host.ReadAsync(services => services.GetRequiredService<IWorkflowDefinitionVersionLayoutStore>()
            .FindByVersionIdAsync(Elsa3ImportHost.Required(sources["input-caller-v1"], "workflowVersionId")));
        Assert.NotNull(callerLayout);
        AssertLayout(callerLayout.Records.Select(record => (record.NodeId, record.X, record.Y)), new Dictionary<string, (double X, double Y)>
        {
            ["input-caller-root"] = (-8.5, 4.25),
            ["call"] = (340.75, 22.5),
            ["on-rejected"] = (510.25, 0.5)
        });

        // A reusable imports as its activity only (2026-11-29), so no workflow version stands beside it to lay out.
        Assert.Null(reusableSource["workflowVersionId"]);
    }

    [Fact]
    public async Task Apply_drafts_reports_an_existing_workflow_draft_and_rolls_back_the_import()
    {
        await using var host = await Elsa3ImportHost.StartAsync();
        // Two versions of one regular workflow: a reusable imports as its activity only (2026-11-29) and has no workflow draft.
        var v1 = JsonNode.Parse(Elsa3ImportHost.Collection("script-done"))!.AsArray().Single()!;
        var v2 = v1.DeepClone();
        v2["id"] = "script-done-v2";
        v2["version"] = 2;
        v1["isLatest"] = false;
        v1["isPublished"] = false;
        var fixture = new JsonArray(v1.DeepClone(), v2);
        var first = await ApplyDraftsAsync(host, fixture, "first-inner-version", "script-done-v1");
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        var firstInner = Source(first.Body, "script-done-v1");
        var workflowDefinitionId = Elsa3ImportHost.Required(firstInner, "workflowDefinitionId");
        var draftBefore = await host.ReadAsync(services => services.GetRequiredService<IWorkflowDefinitionDraftStore>()
            .FindByWorkflowDefinitionIdAsync(workflowDefinitionId));
        Assert.NotNull(draftBefore);
        Assert.Equal(Elsa3ImportHost.Required(firstInner, "workflowVersionId"), draftBefore.SourceVersionId);
        var countsBefore = await host.CountDesignRowsAsync();

        var second = await ApplyDraftsAsync(host, fixture, "second-inner-version", "script-done-v2");

        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
        Assert.Equal("elsa3.import.workflow-draft-conflict", Elsa3ImportHost.Required(second.Body, "errorCode"));
        Assert.Equal(workflowDefinitionId, Elsa3ImportHost.Required(second.Body, "workflowDefinitionId"));
        Assert.Equal(draftBefore.Id, Elsa3ImportHost.Required(second.Body, "workflowDraftId"));
        Assert.Contains("Review the existing workflow draft", Elsa3ImportHost.Required(second.Body, "detail"));
        var countsAfter = await host.CountDesignRowsAsync();
        // The retry uploads a new collection before Apply; only that import-owned collection row may be added.
        var changedTables = countsBefore.Keys.Union(countsAfter.Keys, StringComparer.Ordinal)
            .Where(table => !StringComparer.Ordinal.Equals(table, "elsa3_reusable_import_collections"))
            .Where(table => countsBefore.GetValueOrDefault(table) != countsAfter.GetValueOrDefault(table))
            .Select(table => $"{table}: {countsBefore.GetValueOrDefault(table)} → {countsAfter.GetValueOrDefault(table)}");
        Assert.Empty(changedTables);

        var draftAfter = await host.ReadAsync(services => services.GetRequiredService<IWorkflowDefinitionDraftStore>()
            .FindByWorkflowDefinitionIdAsync(workflowDefinitionId));
        Assert.NotNull(draftAfter);
        Assert.Equal(draftBefore.Id, draftAfter.Id);
        Assert.Equal(draftBefore.SourceVersionId, draftAfter.SourceVersionId);
        Assert.Equal(HttpStatusCode.NotFound, (await host.GetImportStatusAsync("second-inner-version")).StatusCode);
    }

    private static async Task<(HttpStatusCode StatusCode, JsonNode Body)> ApplyDraftsAsync(
        Elsa3ImportHost host,
        JsonArray definitions,
        string idempotencyKey,
        params string[] sourceVersionIds)
    {
        var upload = await host.PostAsync(CollectionsRoute, definitions);
        var handle = Elsa3ImportHost.Required(upload, "collectionHandle");
        var (planId, _) = await host.AnalyzeAsync(handle);
        await host.SelectAsync(handle, planId, sourceVersionIds);
        using var response = await host.Send(HttpMethod.Post, $"{CollectionsRoute}/{Uri.EscapeDataString(handle)}/apply-drafts", new JsonObject
        {
            ["planId"] = planId,
            ["selectedSourceVersionIds"] = new JsonArray(sourceVersionIds.Select(id => (JsonNode?)id).ToArray()),
            ["idempotencyKey"] = idempotencyKey
        });
        return (response.StatusCode, JsonNode.Parse(await response.Content.ReadAsStringAsync())!);
    }

    private static JsonNode Definition(JsonArray definitions, string sourceVersionId) =>
        definitions.Single(definition => Elsa3ImportHost.Required(definition, "id") == sourceVersionId)!;

    private static JsonNode Source(JsonNode body, string sourceVersionId) =>
        body["sources"]!.AsArray().Single(source => Elsa3ImportHost.Required(source, "sourceVersionId") == sourceVersionId)!;

    private static JsonNode Node(JsonNode definition, string nodeId)
    {
        var pending = new Stack<JsonNode>();
        pending.Push(definition);
        while (pending.TryPop(out var candidate))
        {
            if (candidate is JsonObject obj)
            {
                if ((string?)obj["nodeId"] == nodeId)
                    return obj;
                foreach (var child in obj.Select(property => property.Value).OfType<JsonNode>())
                    pending.Push(child);
            }
            else if (candidate is JsonArray array)
            {
                foreach (var child in array.OfType<JsonNode>())
                    pending.Push(child);
            }
        }

        throw new InvalidOperationException($"Fixture node '{nodeId}' was not found.");
    }

    private static void SetPosition(JsonNode definition, string nodeId, double x, double y)
    {
        var designer = (JsonObject)Node(definition, nodeId)["metadata"]!["designer"]!;
        designer["position"] = new JsonObject { ["x"] = x, ["y"] = y };
    }

    private static void RemovePosition(JsonNode definition, string nodeId) =>
        ((JsonObject)Node(definition, nodeId)["metadata"]!["designer"]!).Remove("position");

    private static void AssertLayout(
        IEnumerable<(string NodeId, double X, double Y)> records,
        IReadOnlyDictionary<string, (double X, double Y)> expected)
    {
        var actual = records.ToDictionary(record => record.NodeId, record => (record.X, record.Y), StringComparer.Ordinal);
        Assert.Equal(expected.Count, actual.Count);
        foreach (var (nodeId, position) in expected)
            Assert.Equal(position, actual[nodeId]);
    }
}