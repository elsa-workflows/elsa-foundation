using System.Net;
using System.Text;
using Elsa.Activities.Design.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa3.Activities.Design.Import.Integration.Tests.Support;
using Elsa3.Activities.Design.Import.Models;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Elsa3.Activities.Design.Import.Integration.Tests;

/// <summary>
/// One host that started with <c>Elsa3JsonReconciliation</c> on a folder of Elsa 3 exports, on an empty store: the
/// approval reusable and its caller, the nested <c>inner</c>/<c>outer</c> reusables and a caller of <c>outer</c>, a
/// regular workflow with two versions, and HTTP endpoint workflows. File names put callers before what they call, so the import cannot rely on file order. No request carries a tenant claim
/// while the host starts, so the reusables publish through the startup grant.
/// </summary>
public sealed class FolderImportFixture : IAsyncLifetime
{
    private DirectoryInfo _folder = null!;

    public Elsa3ImportHost Host { get; private set; } = null!;

    public async Task InitializeAsync()
    {
        _folder = Directory.CreateTempSubdirectory("elsa3-folder-");
        Copy("caller-routes-outcome", "a-caller.json");
        // A reusable imports as an activity only, so the nested reusables run from a workflow that uses outer (#6325).
        var nested = System.Text.Json.Nodes.JsonNode.Parse(Elsa3ImportHost.Collection("reusable-calls-reusable"))!.AsArray();
        File.WriteAllText(Path.Join(_folder.FullName, "a-outer-caller.json"), Elsa3ImportHost.CallerOf("outer-v1", nested).ToJsonString());
        WriteTwoVersions("script-done", "d-script-done.json");
        Copy("http-endpoint", "b-http.json");
        Copy("http-empty-headers", "b-http-empty-headers.json");
        Copy("http-headers", "b-http-headers.json");
        Copy("reusable-calls-reusable", "c-nested.json");
        Copy("reusable-two-outcomes", "z-approval.json");
        Host = await Elsa3ImportHost.StartAsync(withHttp: true, reconcileFolder: _folder.FullName);
    }

    private void Copy(string fixture, string fileName) =>
        File.Copy(Path.Join(AppContext.BaseDirectory, "Fixtures", $"{fixture}.json"), Path.Join(_folder.FullName, fileName));

    /// <summary>Writes <paramref name="fixture"/>'s one version as versions 1 (<c>-v1</c>) and 2 (<c>-v2</c>) of its workflow.</summary>
    private void WriteTwoVersions(string fixture, string fileName)
    {
        var v1 = System.Text.Json.Nodes.JsonNode.Parse(Elsa3ImportHost.Collection(fixture))!.AsArray().Single()!;
        var v2 = v1.DeepClone();
        v1["isLatest"] = false;
        v1["isPublished"] = false;
        v2["id"] = $"{fixture}-v2";
        v2["version"] = 2;
        File.WriteAllText(Path.Join(_folder.FullName, fileName), new System.Text.Json.Nodes.JsonArray(v1.DeepClone(), v2).ToJsonString());
    }

    public async Task DisposeAsync()
    {
        await Host.DisposeAsync();
        try
        {
            _folder.Delete(recursive: true);
        }
        catch (IOException)
        {
            // Cleaned with the temp folder later.
        }
    }
}

/// <summary>Spec 235 User Story 1: an Elsa 3 folder becomes runnable Elsa 4 workflows at start.</summary>
public sealed class Elsa3JsonReconciliationTests(FolderImportFixture fixture) : IClassFixture<FolderImportFixture>
{
    private Elsa3ImportHost Host => fixture.Host;

    [Theory]
    [InlineData("caller")]
    [InlineData("http-hello")]
    [InlineData("http-empty-headers")]
    [InlineData("http-headers")]
    [InlineData("outer-v1-caller")]
    [InlineData("script-done")]
    public async Task Each_workflow_is_published_under_its_elsa3_id_in_the_scope_tenant(string definitionId)
    {
        var publication = await Host.ActivePublicationAsync(definitionId);

        Assert.True(publication is not null, $"No active publication of '{definitionId}'. Log: {string.Join(" | ", Host.Warnings.Entries)}");
        Assert.Equal(definitionId, publication.Value.Reference.DefinitionId);
        Assert.Equal(Elsa3ImportHost.TenantId, publication.Value.Reference.TenantId);
    }

    [Theory]
    [InlineData("approval")]
    [InlineData("outer")]
    [InlineData("inner")]
    public async Task A_reusable_has_no_workflow(string definitionId)
    {
        // A reusable imports as its graph activity only (2026-11-29, Joey); running an activity directly is #6325.
        var versions = await Host.ReadAsync(services => services
            .GetRequiredService<Elsa.Workflows.Design.Persistence.Core.Stores.IWorkflowDefinitionVersionStore>()
            .ListByDefinitionAsync(definitionId));

        Assert.Null(await Host.ActivePublicationAsync(definitionId));
        Assert.Empty(versions);
    }

    [Theory]
    [InlineData("caller")]
    [InlineData("http-hello")]
    [InlineData("script-done")]
    public async Task Each_published_workflow_has_one_draft_cloned_from_its_published_version(string definitionId)
    {
        var publication = await Host.ActivePublicationAsync(definitionId);
        var drafts = await Host.ReadAsync(services => services
            .GetRequiredService<Elsa.Workflows.Design.Persistence.Core.Stores.IWorkflowDefinitionDraftStore>()
            .ListByWorkflowDefinitionIdAsync(definitionId));

        Assert.NotNull(publication);
        var draft = Assert.Single(drafts);
        Assert.Equal(publication.Value.Workflow.VersionId, draft.SourceVersionId);
    }

    [Fact]
    public async Task Only_the_newest_version_of_a_workflow_is_published()
    {
        // The folder holds script-done v1 and v2: only v2 is published, and v1 never was.
        var publication = await Host.ActivePublicationAsync("script-done");
        var records = await Host.PublicationRecordsAsync("script-done");

        Assert.NotNull(publication);
        var record = Assert.Single(records);
        Assert.Equal(publication.Value.Workflow.VersionId, record.WorkflowDefinitionVersionId);
        var v1 = await Host.ReadAsync(services => WorkflowVersionIdAsync(services, "script-done", "1.0.0"));
        var v2 = await Host.ReadAsync(services => WorkflowVersionIdAsync(services, "script-done", "2.0.0"));
        Assert.NotNull(v1);
        Assert.Equal(v2, record.WorkflowDefinitionVersionId);
    }

    [Theory]
    [InlineData("approval-v1")]
    [InlineData("inner-v1")]
    [InlineData("inner-v2")]
    [InlineData("outer-v1")]
    public async Task Each_reusable_is_a_published_graph_activity_at_its_elsa3_version(string sourceVersionId)
    {
        var versionId = ReusableActivityImportIdentity.Create("activity-version", sourceVersionId);

        var version = await Host.ReadAsync(services => services.GetRequiredService<IActivityDefinitionLookup>().FindVersion(versionId));

        Assert.NotNull(version);
        Assert.Equal($"{sourceVersionId[^1]}.0.0", version.Version);
    }

    [Fact]
    public void The_start_logs_one_summary_with_what_it_imported_and_published()
    {
        // Reusables: approval, inner v1 and v2, outer. Workflows: caller, outer's caller, the three HTTP workflows and
        // script-done (v2). A reusable has no workflow.
        Assert.Contains(Host.Warnings.Entries, entry =>
            entry.Contains("4 reusable activities and 6 workflows in place; 6 workflows published by this start; 0 skipped", StringComparison.Ordinal));
    }

    private static async Task<string?> WorkflowVersionIdAsync(IServiceProvider services, string definitionId, string version)
    {
        var versions = await services.GetRequiredService<Elsa.Workflows.Design.Persistence.Core.Stores.IWorkflowDefinitionVersionStore>()
            .ListByDefinitionAsync(definitionId);
        return versions.SingleOrDefault(candidate => candidate.Version == version)?.Id;
    }

    [Fact]
    public async Task Caller_runs_the_imported_reusable_and_follows_its_outcome()
    {
        var caller = (await Host.ActivePublicationAsync("caller"))!.Value.Workflow;

        var run = await Host.RunAsync(caller);

        Assert.True(run.Workflow?.Status == WorkflowExecutionStatus.Completed, run.Describe());
        Assert.Contains("on-approved", run.ExecutedNodeIds);
        Assert.DoesNotContain("on-rejected", run.ExecutedNodeIds);
    }

    [Fact]
    public async Task Nested_reusables_run_from_a_caller_of_outer()
    {
        var caller = (await Host.ActivePublicationAsync("outer-v1-caller"))!.Value.Workflow;

        var run = await Host.RunAsync(caller);

        Assert.True(run.Workflow?.Status == WorkflowExecutionStatus.Completed, run.Describe());
        var inner = ReusableActivityImportIdentity.ActivityTypeKey("inner");
        Assert.Contains(run.Activities, state => state.Execution.ActivityType == inner && state.Status == ActivityExecutionStatus.Completed);
    }

    [Fact]
    public async Task Imported_http_endpoint_answers()
    {
        using var response = await Host.Client.PostAsync("workflows/http/elsa3/hello", new StringContent("{}", Encoding.UTF8, "application/json"));

        var body = await response.Content.ReadAsStringAsync();
        if (response.StatusCode != HttpStatusCode.OK)
        {
            var started = System.Text.Json.Nodes.JsonNode.Parse(body)?["started"]?.AsArray().FirstOrDefault()?.GetValue<string>();
            var run = started is null ? null : await Host.WaitForSettledAsync(started);
            Assert.Fail($"{(int)response.StatusCode}: {body}\n{run?.Describe()}");
        }
        Assert.Equal("Hello from Elsa 3", body);
    }

    /// <summary>#3202: Elsa 3 saves an empty response header map; it publishes, and the response is what Elsa 3 sent.</summary>
    [Fact]
    public async Task Imported_http_response_with_the_empty_header_map_answers()
    {
        using var response = await PostAsync("workflows/http/elsa3/empty-headers");

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal("Hello from http-empty-headers", await response.Content.ReadAsStringAsync());
        Assert.False(response.Headers.Contains("X-Demo"));
    }

    /// <summary>#3202: a literal response header map is sent with the response.</summary>
    [Fact]
    public async Task Imported_http_response_sends_its_literal_headers()
    {
        using var response = await PostAsync("workflows/http/elsa3/headers");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Hello from http-headers", await response.Content.ReadAsStringAsync());
        Assert.Equal(["elsa3"], response.Headers.GetValues("X-Demo"));
    }

    private async Task<HttpResponseMessage> PostAsync(string path)
    {
        var response = await Host.Client.PostAsync(path, new StringContent("{}", Encoding.UTF8, "application/json"));
        if ((int)response.StatusCode < 400)
            return response;
        var body = await response.Content.ReadAsStringAsync();
        var started = System.Text.Json.Nodes.JsonNode.Parse(body)?["started"]?.AsArray().FirstOrDefault()?.GetValue<string>();
        var run = started is null ? null : await Host.WaitForSettledAsync(started);
        Assert.Fail($"{(int)response.StatusCode}: {body}\n{run?.Describe()}");
        return response;
    }
}
