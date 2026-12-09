using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa.Activities.Design.Core.Contracts;
using Elsa.Activities.Design.Core.Models;
using Elsa.Activities.Design.Persistence.Core.Contracts;
using Elsa.Activities.Design.Persistence.Core.Entities;
using Elsa.Activities.Design.Persistence.Core.Stores;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa3.Activities.Design.Import.Integration.Tests.Support;
using Elsa3.Activities.Design.Import.Models;
using Elsa3.Activities.Design.Import.Services;
using Elsa3.Models;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Elsa3.Activities.Design.Import.Integration.Tests;

/// <summary>
/// One host that imported two flowchart-bodied reusables declaring Approved and Rejected, <c>reusable-two-outcomes</c>
/// (completes with Approved; declares an <c>approve</c> input it does not read) and <c>reusable-rejects</c> (completes
/// with Rejected), and a flowchart caller of each with one branch per outcome. Each body chooses its outcome from a
/// constant; bodies that read values are covered by <see cref="ImportedReusableValueReadTests"/>. Shared by the
/// scenarios that read or run that import.
/// </summary>
public sealed class ImportedApprovalFixture : IAsyncLifetime
{
    public const string IdempotencyKey = "import-approval";

    public Elsa3ImportHost Host { get; private set; } = null!;
    public ApplyResponse Apply { get; private set; } = null!;
    public IReadOnlyList<JsonNode> Items { get; private set; } = [];
    public JsonNode Reusable { get; private set; } = null!;
    public JsonNode Rejecting { get; private set; } = null!;

    /// <summary>The plan's id for the imported activity version, which callers reference.</summary>
    public string ActivityVersionId => Elsa3ImportHost.Required(Reusable, "activityDefinitionVersionId");

    public async Task InitializeAsync()
    {
        Host = await Elsa3ImportHost.StartAsync();
        var (apply, items) = await Host.ImportAsync(
            IdempotencyKey, "reusable-two-outcomes", "reusable-rejects", "caller-routes-outcome", "caller-routes-rejection");
        Apply = apply;
        Items = items;
        Reusable = items.Single(item => Elsa3ImportHost.Required(item, "sourceVersionId") == "approval-v1");
        Rejecting = items.Single(item => Elsa3ImportHost.Required(item, "sourceVersionId") == "rejection-v1");
    }

    public string WorkflowVersionId(string sourceVersionId) => Elsa3ImportHost.Required(
        Items.Single(item => Elsa3ImportHost.Required(item, "sourceVersionId") == sourceVersionId), "workflowVersionId");

    /// <summary>Publishes an imported workflow version once; the scenarios that run it share the publication.</summary>
    public async Task<PublishedWorkflow> PublishAsync(string workflowVersionId)
    {
        if (!_published.TryGetValue(workflowVersionId, out var published))
            _published[workflowVersionId] = published = await Host.PublishWorkflowAsync(workflowVersionId);
        return published;
    }

    private readonly Dictionary<string, PublishedWorkflow> _published = new(StringComparer.Ordinal);

    public async Task DisposeAsync() => await Host.DisposeAsync();
}

/// <summary>
/// Spec 246 User Story 1: an imported Elsa 3 reusable activity is published by the apply and runs as a graph activity,
/// from a caller (a reusable imports as an activity only; running one directly is #6325); a reusable the graph provider
/// cannot hold is refused.
/// </summary>
public sealed class ImportedReusableRunsTests(ImportedApprovalFixture fixture) : IClassFixture<ImportedApprovalFixture>
{
    private Elsa3ImportHost Host => fixture.Host;

    [Fact]
    public async Task Applied_reusable_has_an_active_publication_contract_outcomes_facet_and_template()
    {
        Assert.Equal(HttpStatusCode.Created, fixture.Apply.StatusCode);
        var states = fixture.Apply.Body["publications"]!.AsArray();
        Assert.Equal(["approval-v1", "rejection-v1"], states.Select(state => Elsa3ImportHost.Required(state, "sourceVersionId")).Order(StringComparer.Ordinal));
        Assert.All(states, state => Assert.True((int?)state!["status"] == (int)ReusableActivityPublicationStatus.Published, $"Not published: {state!.ToJsonString()}"));
        var approval = states.Single(state => Elsa3ImportHost.Required(state, "sourceVersionId") == "approval-v1");
        Assert.Equal(fixture.ActivityVersionId, Elsa3ImportHost.Required(approval, "activityDefinitionVersionId"));

        var publication = await PublicationAsync();
        Assert.Equal(ActivityDefinitionVersionLifecycle.Active, publication.Lifecycle);
        Assert.Equal("1.1.0", publication.Version);
        var template = await Host.ReadAsync(services => services.GetRequiredService<IExecutableActivityTemplateReader>().FindAsync(publication.TemplateId).AsTask());
        Assert.NotNull(template);
        Assert.Equal(publication.TemplateHash, template.TemplateHash);
    }

    [Fact]
    public async Task Contract_and_facet_carry_done_and_each_converted_outcome()
    {
        var publication = await PublicationAsync();
        Assert.Equal(["Approved", "Done", "Rejected"], publication.Contract.Outcomes.Select(outcome => outcome.Name).Order(StringComparer.Ordinal));
        Assert.Equal("approve", Assert.Single(publication.Contract.Inputs).Name);

        var version = await Host.ReadAsync(services => services.GetRequiredService<IActivityDefinitionLookup>().FindVersion(fixture.ActivityVersionId));
        var facet = Assert.Single(version!.DesignFacets, facet => facet.Kind == "elsa.outcomes");
        var ports = facet.Payload.GetProperty("ports").EnumerateArray().Select(port => port.GetProperty("name").GetString()).Order(StringComparer.Ordinal);
        Assert.Equal(["Approved", "Done", "Rejected"], ports);
    }

    [Fact]
    public async Task Caller_runs_the_published_activity_with_its_input()
    {
        // The caller binds a literal to the activity's declared approve input; this body does not read it.
        var caller = await fixture.PublishAsync(fixture.WorkflowVersionId("caller-v1"));

        var run = await Host.RunAsync(caller);

        Assert.True(run.Workflow?.Status == WorkflowExecutionStatus.Completed, run.Describe());
        Assert.Equal(ActivityExecutionStatus.Completed, Node(run, "call").Status);
        Assert.Contains("on-approved", run.ExecutedNodeIds);
    }

    [Theory]
    [InlineData("caller-v1", "on-approved", "on-rejected")]
    [InlineData("rejection-caller-v1", "on-rejected", "on-approved")]
    public async Task Flowchart_caller_follows_the_non_done_outcome(string callerVersionId, string taken, string notTaken)
    {
        var caller = await fixture.PublishAsync(fixture.WorkflowVersionId(callerVersionId));

        var run = await Host.RunAsync(caller);

        Assert.True(run.Workflow?.Status == WorkflowExecutionStatus.Completed, run.Describe());
        Assert.Equal(ActivityExecutionStatus.Completed, Node(run, taken).Status);
        Assert.DoesNotContain(notTaken, run.ExecutedNodeIds);
    }

    [Fact]
    public void Reusable_imports_as_its_activity_only()
    {
        // No workflow is built for a reusable (2026-11-29, Joey); running an activity directly is #6325.
        Assert.All([fixture.Reusable, fixture.Rejecting], item =>
        {
            Assert.Null(item["workflowDefinitionId"]);
            Assert.Null(item["workflowVersionId"]);
        });
        var reusableSources = fixture.Apply.Body["sources"]!.AsArray().Where(source => source!["activityDefinitionId"] is not null).ToArray();
        Assert.Equal(2, reusableSources.Length);
        Assert.All(reusableSources, source =>
        {
            Assert.Null(source!["workflowDefinitionId"]);
            Assert.Null(source["workflowNavigationIdentity"]);
        });
    }

    [Fact]
    public async Task Flowchart_bodied_reusable_publishes_and_runs()
    {
        var publication = await PublicationAsync();
        Assert.Equal(ReusableActivityImportDrafts.GraphProviderKey, publication.Provider.ProviderKey);
        var caller = await fixture.PublishAsync(fixture.WorkflowVersionId("rejection-caller-v1"));

        var run = await Host.RunAsync(caller);

        Assert.True(run.Workflow?.Status == WorkflowExecutionStatus.Completed, run.Describe());
        // The body ran: its flowchart, the decision and the one Complete it reached.
        Assert.Contains(run.Activities, state => state.ActivityType == "Elsa.Activities.Flowchart.Activities.Flowchart");
        Assert.Contains(run.Activities, state => state.ActivityType == "Elsa.Activities.If.Activities.If" && state.Status == ActivityExecutionStatus.Completed);
        Assert.Single(run.Activities, state => state.ActivityType == "Elsa.Activities.Graph.Runtime.Activities.Complete" && state.Status == ActivityExecutionStatus.Completed);
    }

    [Fact]
    public Task Reusable_using_Finish_is_refused_and_nothing_is_written() =>
        AssertRefusedAsync("reusable-finishes", Elsa3ActivityDiagnosticCodes.ReusableFinishUnsupported);

    /// <summary>Applies the one reusable of <paramref name="fixtureName"/> in a fresh host; the refusal writes nothing.</summary>
    private static async Task AssertRefusedAsync(string fixtureName, string code)
    {
        await using var host = await Elsa3ImportHost.StartAsync();
        var handle = await host.UploadCollectionAsync(fixtureName);
        var (planId, items) = await host.AnalyzeAsync(handle);
        var before = await host.CountDesignRowsAsync();

        var apply = await host.ApplyAsync(handle, planId, fixtureName, Elsa3ImportHost.Required(Assert.Single(items), "sourceVersionId"));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, apply.StatusCode);
        Assert.Contains(code, apply.DiagnosticCodes);
        Assert.Equal(before, await host.CountDesignRowsAsync());
        Assert.Equal(HttpStatusCode.NotFound, (await host.GetImportStatusAsync(fixtureName)).StatusCode);
    }

    private async Task<ActivityDefinitionVersionPublication> PublicationAsync() =>
        await Host.ReadAsync(services => services.GetRequiredService<IActivityDefinitionVersionPublicationStore>().FindAsync(fixture.ActivityVersionId))
        ?? throw new InvalidOperationException($"Activity version '{fixture.ActivityVersionId}' has no publication: {fixture.Apply.Body.ToJsonString()}");

    private static ActivityExecutionInspectionSummaryProjection Node(RunState run, string nodeId) =>
        run.Activities.SingleOrDefault(state => state.AuthoredActivityId == nodeId)
        ?? throw new Xunit.Sdk.XunitException($"Node '{nodeId}' did not run: {run.Describe()}.");
}

/// <summary>
/// An imported Elsa 3 reusable whose body uses a direct Input binding converts, publishes and runs,
/// reading the value its caller passed. Result reads and captures are converted (mapping tests)
/// but not run here: a converted RunJavaScript's Object result cannot feed a Boolean input without a conversion.
/// </summary>
public sealed class ImportedReusableValueReadTests
{
    [Fact]
    public async Task Reimport_after_converter_revision_bump_publishes_and_runs_without_replacing_the_legacy_draft()
    {
        var fixtureNames = new[] { "reusable-reads-input", "caller-passes-input" };
        await using var legacyHost = await Elsa3ImportHost.StartAsync(
            withPublishSeam: true,
            refuseAllPublications: true,
            converterRevision: 0);
        Assert.Equal(0, await legacyHost.ReadAsync(services =>
            Task.FromResult(services.GetRequiredService<Elsa3.Activities.Design.Import.Contracts.IElsa3ConverterRevision>().Current)));

        var legacy = await legacyHost.ImportSelectionAsync("legacy-input-import", fixtureNames);
        Assert.Contains(PublicationEntry.Of(legacy.Apply.Body), entry => entry.SourceVersionId == "input-reader-v1" && entry.Status == ReusableActivityPublicationStatus.Refused);
        var legacyVersionId = legacy.VersionId("input-reader-v1");
        var legacyCallerVersionId = Elsa3ImportHost.Required(legacy.Item("input-caller-v1"), "workflowVersionId");
        var legacyDraftId = ReusableActivityImportIdentity.Create("activity-draft", "input-reader-v1");
        var legacyDraft = await legacyHost.ReadAsync(services =>
            services.GetRequiredService<IActivityDefinitionDraftStore>().FindAsync(legacyDraftId));
        Assert.NotNull(legacyDraft);
        var layout = await legacyHost.ReadAsync(services =>
            services.GetRequiredService<IActivityDefinitionLayoutStore>().FindDraftLayoutAsync(legacyDraftId));
        Assert.NotNull(layout);

        var stalePayload = ReplaceInputReferenceWithLegacyDefinition(legacyDraft.State.Provider.Payload, "approve");
        var staleState = legacyDraft.State with
        {
            Provider = legacyDraft.State.Provider with { Payload = stalePayload }
        };
        await legacyHost.ReadAsync(services => services.GetRequiredService<IReplaceActivityDraftCommand>().ExecuteAsync(
            new(legacyDraft.Id, legacyDraft.Revision, staleState, layout.Records.ToArray(), legacyDraft.PresentationLabel)
            {
                ActivityPresentation = layout.ActivityPresentation.ToArray()
            }));

        var upgradedHost = await legacyHost.RestartAsync();
        await using (upgradedHost)
        {
            var retried = await upgradedHost.ImportSelectionAsync("revised-input-import", fixtureNames);
            Assert.Equal(HttpStatusCode.Created, retried.Apply.StatusCode);
            var revisedActivity = retried.Item("input-reader-v1");
            var revisedVersionId = Elsa3ImportHost.Required(revisedActivity, "activityDefinitionVersionId");
            var revisedCallerVersionId = Elsa3ImportHost.Required(retried.Item("input-caller-v1"), "workflowVersionId");
            Assert.NotEqual(legacyVersionId, revisedVersionId);
            Assert.NotEqual(legacyCallerVersionId, revisedCallerVersionId);
            Assert.Contains(PublicationEntry.Of(retried.Apply.Body), entry =>
                entry.SourceVersionId == "input-reader-v1" && entry.VersionId == revisedVersionId && entry.Status == ReusableActivityPublicationStatus.Published);

            var preservedDraft = await upgradedHost.ReadAsync(services =>
                services.GetRequiredService<IActivityDefinitionDraftStore>().FindAsync(legacyDraftId));
            Assert.NotNull(preservedDraft);
            Assert.Equal(legacyDraftId, preservedDraft.Id);
            Assert.Equal(legacyDraft.SourceVersionId, preservedDraft.SourceVersionId);
            Assert.Equal(stalePayload.GetRawText(), preservedDraft.State.Provider.Payload.GetRawText());

            var caller = await upgradedHost.PublishWorkflowAsync(revisedCallerVersionId);
            var run = await upgradedHost.RunAsync(caller, new JsonObject { ["approve"] = true });
            Assert.True(run.Workflow?.Status == WorkflowExecutionStatus.Completed, run.Describe());
            Assert.Contains("on-rejected", run.ExecutedNodeIds);
            Assert.DoesNotContain("on-approved", run.ExecutedNodeIds);
        }
    }

    [Fact]
    public async Task A_body_reads_the_value_its_caller_passed_not_the_callers_own_input()
    {
        // The caller's own approve input is true, but it passes false to the activity.
        await using var host = await Elsa3ImportHost.StartAsync();
        var (_, items) = await host.ImportAsync("caller-passes-input", "reusable-reads-input", "caller-passes-input");
        var callerVersionId = Elsa3ImportHost.Required(
            items.Single(item => Elsa3ImportHost.Required(item, "sourceVersionId") == "input-caller-v1"), "workflowVersionId");
        var caller = await host.PublishWorkflowAsync(callerVersionId);

        var run = await host.RunAsync(caller, new JsonObject { ["approve"] = true });

        Assert.True(run.Workflow?.Status == WorkflowExecutionStatus.Completed, run.Describe());
        Assert.Contains("on-rejected", run.ExecutedNodeIds);
        Assert.DoesNotContain("on-approved", run.ExecutedNodeIds);
    }

    private static JsonElement ReplaceInputReferenceWithLegacyDefinition(JsonElement payload, string name)
    {
        var root = JsonNode.Parse(payload.GetRawText());
        Assert.NotNull(root);
        var replacements = ReplaceReferences(root, name);
        Assert.Equal(1, replacements);
        return JsonSerializer.SerializeToElement(root);
    }

    private static int ReplaceReferences(JsonNode? node, string name)
    {
        if (node is JsonObject obj)
        {
            if (string.Equals((string?)obj["referenceKey"], name, StringComparison.Ordinal))
            {
                obj.Remove("referenceKey");
                obj["name"] = name;
                obj["displayName"] = "Approve";
                obj["type"] = "Boolean";
                obj["description"] = "Caller-provided approval input";
                return 1;
            }

            return obj.Sum(property => ReplaceReferences(property.Value, name));
        }

        return node is JsonArray array ? array.Sum(child => ReplaceReferences(child, name)) : 0;
    }
}

/// <summary>
/// Spec 1241 SC-001: the Elsa 3 reusable <c>ApplyDiscount</c>, whose script sets its own variable
/// (<c>setTotal(getTotal() * 0.9)</c>), imports with no refusal, publishes and returns the discounted total on every call.
/// </summary>
public sealed class ImportedReusableVariableWriteTests
{
    [Fact(Skip = "#6737: publishing the caller returns 409 definition_unsupported on the kernel host (\"Variable 'total' is not a variable of the reusable activity 'call', whose body sees only its own\"). Placement names the scope of the activity's own variables by the placed activity, and the kernel mapping accepts only the template's scope names.")]
    public async Task ApplyDiscount_imports_publishes_and_discounts_on_every_call()
    {
        await using var host = await Elsa3ImportHost.StartAsync();
        var (apply, items, caller) = await host.ImportCalledAsync("apply-discount", "apply-discount-v1", null, "reusable-apply-discount");
        Assert.Equal(HttpStatusCode.Created, apply.StatusCode);
        var reusable = Assert.Single(items);
        var approved = await host.ResolveBodyNodeIdAsync(caller, "approved");

        // Two calls: each activation starts from Total = 100, so each discounts to 90.
        foreach (var _ in Enumerable.Range(0, 2))
        {
            var run = await host.RunAsync(caller);

            Assert.True(run.Workflow?.Status == WorkflowExecutionStatus.Completed, run.Describe());
            Assert.Contains(run.Activities, state =>
                state.ActivityType == Elsa3ImportHost.Required(reusable, "activityTypeKey") && state.Status == ActivityExecutionStatus.Completed);
            // The Actor timeline carries no outcome names. The body's decision reads the discounted total, so the one
            // Complete it reaches is the Approved one.
            var complete = Assert.Single(run.Activities, state => state.ActivityType == "Elsa.Activities.Graph.Runtime.Activities.Complete");
            Assert.Equal(approved, complete.ExecutableNodeId);
            Assert.Single(run.Activities, state => state.ActivityType.EndsWith("RunJavaScript", StringComparison.Ordinal) && state.Status == ActivityExecutionStatus.Completed);
        }
    }
}
