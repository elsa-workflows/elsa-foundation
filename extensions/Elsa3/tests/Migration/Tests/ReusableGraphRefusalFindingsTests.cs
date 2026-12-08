using System.Text.Json;
using Elsa.Activities.Design.Core.Models;
using Elsa.Persistence.Core.Models;
using Elsa.Workflows.Publishing.Core.Contracts;
using Elsa.Workflows.Publishing.Core.Models;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa3.Activities.Design.Import.Models;
using Elsa3.Activities.Design.Import.Reconciliation.Models;
using Elsa3.Activities.Design.Import.Reconciliation.Services;
using Elsa3.Activities.Design.Import.Services;
using Elsa3.Migration.Tooling;
using Elsa3.Migration.Tooling.Report;
using Elsa3.Models;

namespace Elsa3.Migration.Tests;

/// <summary>
/// A reusable workflow whose converted body Elsa 4 refuses is reported at the step: publishing itself reports a provider
/// diagnostic by its code and declared text only, so the migration run keeps what the graph provider said and the report
/// names the node, its path in the Elsa 3 source, the provider's message and what to change in Elsa 3.
/// </summary>
public sealed class ReusableGraphRefusalFindingsTests
{
    private const string Code = "activity.graph.script-write";
    private const string Sanitized = "The activity provider reported an issue.";
    private const string Own = "Body node 'Workflow1:Script' writes variable 'Total', which the reusable workflow does not declare.";

    [Fact]
    public void A_refused_reusable_body_is_reported_at_the_step_with_its_Elsa_3_path()
    {
        var item = Reusable();
        var state = new ReusableActivityPublicationState("acme-activity", item.Definition.Id, ReusableActivityPublicationStatus.Refused, Code,
            [new ActivityDiagnostic(Code, ActivityDiagnosticSeverity.Error, Sanitized, new ActivityDiagnosticSubject("ActivityDraft", "draft"))]);
        var recorder = new GraphPublishDiagnosticRecorder();
        recorder.Record(ReusableActivityImportIdentity.ActivityDraft(item.Definition.Id, 0),
            [new RecordedGraphDiagnostic(Code, ActivityDiagnosticSeverity.Error, Own, "Workflow1:Script")]);

        var definition = Assert.Single(Collect(item, state, recorder).Definitions);

        var finding = Assert.Single(definition.Findings, finding => finding.Severity == FindingSeverity.Error);
        Assert.Equal(Code, finding.Code);
        Assert.Equal(FindingStage.Publish, finding.Stage);
        Assert.Equal("Workflow1:Script", finding.NodeId);
        Assert.Equal("$.root.activities[1]", finding.Path);
        Assert.Equal(Own, finding.Message);
        Assert.Contains("In Elsa 3, at the step this finding names, write a variable the reusable workflow declares", finding.Guidance, StringComparison.Ordinal);
        Assert.True(finding.PublishStoppedHere);
        Assert.DoesNotContain(definition.Findings, other => other.Message == Sanitized);
    }

    // The Set Output type refusal names the output, read from the Elsa 3 activity the finding's node is.
    [Fact]
    public void A_set_output_type_refusal_names_the_output_it_sets()
    {
        const string code = GraphPublishDiagnosticRecorder.SetOutputBindingInvalid;
        const string elsa4 = "Activity node 'Workflow1:SetVerdict' input 'value' expects 'Boolean', but its portable expression declares result type 'Any'.";
        var item = Reusable(new Elsa3Activity
        {
            Id = "SetVerdict", NodeId = "Workflow1:SetVerdict", Name = "SetVerdict", Type = "Elsa.SetOutput",
            AdditionalProperties = new Dictionary<string, JsonElement>
            {
                ["outputName"] = JsonSerializer.SerializeToElement(new { typeName = "String", expression = new { type = "Literal", value = "AcmeVerdict" } })
            }
        });
        var state = new ReusableActivityPublicationState("acme-activity", item.Definition.Id, ReusableActivityPublicationStatus.Refused, code,
            [new ActivityDiagnostic(code, ActivityDiagnosticSeverity.Error, Sanitized, new ActivityDiagnosticSubject("ActivityDraft", "draft"))]);
        var recorder = new GraphPublishDiagnosticRecorder();
        recorder.Record(ReusableActivityImportIdentity.ActivityDraft(item.Definition.Id, 0),
            [new RecordedGraphDiagnostic(code, ActivityDiagnosticSeverity.Error, elsa4, "Workflow1:SetVerdict")]);

        var definition = Assert.Single(Collect(item, state, recorder).Definitions);

        var finding = Assert.Single(definition.Findings, finding => finding.Severity == FindingSeverity.Error);
        Assert.StartsWith("Set Output 'Workflow1:SetVerdict' sets output 'AcmeVerdict' (the entry with that 'name' in the workflow's top-level 'outputs' list). " +
                          "The value of this Set Output does not have the type of the output it sets", finding.Message, StringComparison.Ordinal);
        Assert.EndsWith(elsa4, finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Without_a_recorded_diagnostic_the_publication_diagnostic_is_reported_as_publishing_gave_it()
    {
        var item = Reusable();
        var state = new ReusableActivityPublicationState("acme-activity", item.Definition.Id, ReusableActivityPublicationStatus.Refused, Code,
            [new ActivityDiagnostic(Code, ActivityDiagnosticSeverity.Error, Sanitized, new ActivityDiagnosticSubject("ActivityDraft", "draft"))]);

        var definition = Assert.Single(Collect(item, state, new GraphPublishDiagnosticRecorder()).Definitions);

        var finding = Assert.Single(definition.Findings, finding => finding.Severity == FindingSeverity.Error);
        Assert.Equal(Sanitized, finding.Message);
        Assert.Null(finding.Path);
    }

    [Theory]
    [InlineData("activity.graph.body-capture-type-incompatible")]
    [InlineData("activity.graph.script-write")]
    [InlineData("activity.graph.variable-reference")]
    [InlineData("activity.graph.body-input-unknown")]
    [InlineData("activity.graph.body-variable-unknown")]
    [InlineData("activity.graph.body-variable-scope-invisible")]
    [InlineData("activity.graph.body-capture-target-unknown")]
    [InlineData("activity.graph.body-producer-unknown")]
    public void Every_known_graph_refusal_says_what_Elsa_3_did_what_to_change_there_and_shows_it(string code)
    {
        var guidance = GraphPublishDiagnosticRecorder.GuidanceFor(code);

        Assert.Contains("Elsa 3 ", guidance, StringComparison.Ordinal);
        Assert.Contains("Elsa 4 ", guidance, StringComparison.Ordinal);
        Assert.Contains("In Elsa 3, at the step this finding names, ", guidance, StringComparison.Ordinal);
        Assert.Contains("Before: ", guidance, StringComparison.Ordinal);
        Assert.Contains("After: ", guidance, StringComparison.Ordinal);
        Assert.Contains("run the migration again", guidance, StringComparison.Ordinal);
        Assert.DoesNotContain("after conversion", guidance, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("after import", guidance, StringComparison.OrdinalIgnoreCase);
    }

    // Elsa 4's own text speaks of "input 'value'" and a "portable expression"; the finding says what those are first.
    [Fact]
    public void A_set_output_type_refusal_reads_in_the_authors_words()
    {
        const string elsa4 = "Activity node 'n' input 'value' expects 'Boolean', but its portable expression declares result type 'Any'.";

        var message = GraphPublishDiagnosticRecorder.MessageFor("activity.graph.set-output-binding-invalid", elsa4);

        Assert.StartsWith("The value of this Set Output does not have the type of the output it sets, and Elsa 4 does not convert it on the write.", message, StringComparison.Ordinal);
        Assert.Contains("its \"input 'value'\" is the value of the Set Output, and a \"portable expression\" is a JavaScript or Liquid expression", message, StringComparison.Ordinal);
        Assert.EndsWith(elsa4, message, StringComparison.Ordinal);
        Assert.Equal(elsa4, GraphPublishDiagnosticRecorder.MessageFor("activity.graph.script-write", elsa4));
        // The same code for another cause is not a type mismatch, and is not called one.
        const string other = "Activity node 'n' input 'value' carries no expression text.";
        Assert.Equal(other, GraphPublishDiagnosticRecorder.MessageFor("activity.graph.set-output-binding-invalid", other));
    }

    [Fact]
    public void A_graph_refusal_the_run_does_not_know_still_points_at_the_Elsa_3_step()
    {
        var guidance = GraphPublishDiagnosticRecorder.GuidanceFor("activity.graph.some-later-code");

        Assert.Contains("In Elsa 3, change the step this finding names", guidance, StringComparison.Ordinal);
        Assert.Contains("report a converter gap", guidance, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_refused_graph_compilation_records_what_the_graph_provider_itself_reported()
    {
        var recorder = new GraphPublishDiagnosticRecorder();
        var raw = new Compiler(ReusableActivityImportDrafts.GraphProviderKey,
            new ActivityDiagnostic(Code, ActivityDiagnosticSeverity.Error, Own, Subject, new ActivityDiagnosticLocation(JsonPointer: "/body/nodes/1/inputs/script")));
        var guarded = new Compiler(ReusableActivityImportDrafts.GraphProviderKey, new ActivityDiagnostic(Code, ActivityDiagnosticSeverity.Error, Sanitized, Subject));
        var registry = new RecordingCompilerRegistry(new Registry(guarded), [raw], recorder);

        var result = await registry.Resolve(ReusableActivityImportDrafts.GraphProviderKey, "1").CompileAsync(Request("draft-1"));

        // Publishing sees what it saw before.
        Assert.Equal(Sanitized, Assert.Single(result.Diagnostics).Message);
        var recorded = Assert.Single(recorder.Find("draft-1"));
        Assert.Equal(new RecordedGraphDiagnostic(Code, ActivityDiagnosticSeverity.Error, Own, "Workflow1:Script"), recorded);
    }

    [Fact]
    public async Task A_graph_compilation_without_an_error_records_nothing_and_does_not_compile_again()
    {
        var recorder = new GraphPublishDiagnosticRecorder();
        var raw = new Compiler(ReusableActivityImportDrafts.GraphProviderKey);
        var registry = new RecordingCompilerRegistry(new Registry(new Compiler(ReusableActivityImportDrafts.GraphProviderKey)), [raw], recorder);

        await registry.Resolve(ReusableActivityImportDrafts.GraphProviderKey, "1").CompileAsync(Request("draft-1"));

        Assert.Empty(recorder.Find("draft-1"));
        Assert.Equal(0, raw.Calls);
    }

    [Fact]
    public async Task Another_providers_refusal_is_not_recorded()
    {
        var recorder = new GraphPublishDiagnosticRecorder();
        var raw = new Compiler(ReusableActivityImportDrafts.GraphProviderKey);
        var other = new Compiler("acme.provider", new ActivityDiagnostic("acme.refused", ActivityDiagnosticSeverity.Error, Sanitized, Subject));
        var registry = new RecordingCompilerRegistry(new Registry(other), [raw], recorder);

        await registry.Resolve("acme.provider", "1").CompileAsync(Request("draft-1"));

        Assert.Empty(recorder.Find("draft-1"));
        Assert.Equal(0, raw.Calls);
    }

    private static ActivityDiagnosticSubject Subject => new("ActivityDraft", "draft-1");

    private static ActivityTemplateCompilationRequest Request(string draftId)
    {
        using var payload = JsonDocument.Parse("""
            { "body": { "nodes": [
              { "nodeId": "Workflow1:Start", "inputs": {} },
              { "nodeId": "Workflow1:Script", "inputs": { "script": { "value": "setTotal(1)" } } } ] } }
            """);
        return new ActivityTemplateCompilationRequest("acme-activity", "acme.activity", draftId, 1, "1.0.0", null!,
            new ActivityProviderManifest(ReusableActivityImportDrafts.GraphProviderKey, "1", payload.RootElement.Clone()), [], "fingerprint");
    }

    private static ExportItem Reusable(params Elsa3Activity[] more) =>
        new("acme-totals.json", new Elsa3WorkflowDefinition
        {
            Id = "acme-totals-v1", DefinitionId = "acme-totals", Name = "AcmeTotals", Version = 1, IsPublished = true, IsLatest = true,
            Options = new() { UsableAsActivity = true },
            Root = new Elsa3Activity
            {
                Id = "Flowchart1", NodeId = "Workflow1:Flowchart1", Name = "Flowchart1", Type = "Elsa.Flowchart",
                Activities =
                [
                    new Elsa3Activity { Id = "Start", NodeId = "Workflow1:Start", Name = "Start", Type = "Elsa.Start" },
                    new Elsa3Activity { Id = "Script", NodeId = "Workflow1:Script", Name = "Script", Type = "Elsa.RunJavaScript" },
                    .. more
                ]
            }
        });

    private static CollectedRun Collect(ExportItem item, ReusableActivityPublicationState state, GraphPublishDiagnosticRecorder recorder)
    {
        var planItem = new ReusableActivityImportItem(item.Definition.DefinitionId, item.Definition.Id, 1, "fingerprint", true,
            $"wf-{item.Definition.DefinitionId}", $"wfv-{item.Definition.DefinitionId}", null, null, null, [], [], [], []);
        var skip = new Elsa3SkippedItem(Code, item.File, item.Definition.DefinitionId, 1, "cause", SourceVersionId: item.Definition.Id);
        var result = new Elsa3ImportRunResult(new PersistenceScope(PersistenceScope.DefaultValue), [planItem], [skip], [state], [], [], null, [], []);
        return Elsa3MigrationRun.Collect(new VersionSelectionResult([item], [], []), [result], recorder);
    }

    private sealed class Registry(IActivityTemplateProviderCompiler compiler) : IActivityTemplateProviderCompilerRegistry
    {
        public void Add(IActivityTemplateProviderCompiler added) => throw new NotSupportedException();

        public IActivityTemplateProviderCompiler Resolve(string providerKey, string manifestSchemaVersion) => compiler;

        public bool TryResolve(string providerKey, string manifestSchemaVersion, out IActivityTemplateProviderCompiler? resolved)
        {
            resolved = compiler;
            return true;
        }
    }

    private sealed class Compiler(string providerKey, params ActivityDiagnostic[] diagnostics) : IActivityTemplateProviderCompiler
    {
        public int Calls { get; private set; }
        public string ProviderKey => providerKey;
        public string CompilerFingerprint => "fingerprint";
        public IReadOnlySet<string> SupportedManifestSchemas { get; } = new HashSet<string> { "1" };

        public ValueTask<ActivityTemplateCompilation> CompileAsync(ActivityTemplateCompilationRequest request, CancellationToken cancellationToken = default)
        {
            Calls++;
            return ValueTask.FromResult(new ActivityTemplateCompilation(null, new Dictionary<string, WorkflowExecutableResumeTarget>(), [], [], [],
                new(0, 0, 0, 0, 0, 0, 0), CompilerFingerprint, [], diagnostics));
        }
    }
}
