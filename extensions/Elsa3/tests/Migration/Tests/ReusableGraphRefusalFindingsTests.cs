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

    // A draft that compiles with a warning can still be refused for another reason; the report then needs the
    // warning as the graph provider wrote it, because publishing passes on a copy without its message and its place.
    [Fact]
    public async Task A_graph_compilation_with_only_a_warning_records_it_as_the_graph_provider_wrote_it()
    {
        const string code = "activity.graph.unordered-variable-write";
        const string own = "Variable 'Total' in scope 'workflow' is written by 2 nodes whose order the definition does not fix: 'Workflow1:Start', 'Workflow1:Script'.";
        var recorder = new GraphPublishDiagnosticRecorder();
        var raw = new Compiler(ReusableActivityImportDrafts.GraphProviderKey,
            new ActivityDiagnostic(code, ActivityDiagnosticSeverity.Warning, own, Subject, new ActivityDiagnosticLocation(JsonPointer: "/body/nodes/1")));
        var guarded = new Compiler(ReusableActivityImportDrafts.GraphProviderKey, new ActivityDiagnostic(code, ActivityDiagnosticSeverity.Warning, Sanitized, Subject));
        var registry = new RecordingCompilerRegistry(new Registry(guarded), [raw], recorder);

        await registry.Resolve(ReusableActivityImportDrafts.GraphProviderKey, "1").CompileAsync(Request("draft-1"));

        Assert.Equal(new RecordedGraphDiagnostic(code, ActivityDiagnosticSeverity.Warning, own, "Workflow1:Script"), Assert.Single(recorder.Find("draft-1")));
    }

    // The warning of a reusable that is refused for a part the host lacks: reported at its step with the provider's
    // message, and with guidance that says it is no refusal.
    [Theory]
    [InlineData("activity.graph.unordered-variable-write")]
    // A warning without words of its own still is no refusal.
    [InlineData("activity.graph.script-computed-write")]
    public void A_warning_on_a_refused_reusable_keeps_its_message_and_its_step(string code)
    {
        const string own = "Variable 'Total' in scope 'workflow' is written by 2 nodes whose order the definition does not fix: 'Workflow1:Start', 'Workflow1:Script'.";
        var item = Reusable();
        var state = new ReusableActivityPublicationState("acme-activity", item.Definition.Id, ReusableActivityPublicationStatus.Refused, RuntimeConsumerRefusal.Missing,
        [
            ConsumerDiagnostic(RuntimeConsumerRefusal.Missing, "acme.consumer", "1"),
            new ActivityDiagnostic(code, ActivityDiagnosticSeverity.Warning, Sanitized, Subject)
        ]);
        var recorder = new GraphPublishDiagnosticRecorder();
        recorder.Record(ReusableActivityImportIdentity.ActivityDraft(item.Definition.Id, 0),
            [new RecordedGraphDiagnostic(code, ActivityDiagnosticSeverity.Warning, own, "Workflow1:Script")]);

        var definition = Assert.Single(Collect(item, state, recorder).Definitions);

        var warning = Assert.Single(definition.Findings, finding => finding.Code == code);
        Assert.Equal((FindingSeverity.Warning, "Workflow1:Script", "$.root.activities[1]", own), (warning.Severity, warning.NodeId, warning.Path, warning.Message));
        Assert.StartsWith("This is a warning, not a refusal", warning.Guidance, StringComparison.Ordinal);
        Assert.DoesNotContain("run the migration again", warning.Guidance, StringComparison.Ordinal);
        Assert.False(warning.PublishStoppedHere);
    }

    [Fact]
    public async Task A_graph_compilation_without_a_diagnostic_records_nothing_and_does_not_compile_again()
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

    // The host lacks the part that runs a step of the body: Elsa 4's diagnostic names a consumer and a schema, no step,
    // and its remediation speaks to the operator. The report names the steps that need the part and says that no
    // change in Elsa 3 lifts it.
    [Fact]
    public void A_refusal_for_a_part_the_host_lacks_names_the_body_steps_that_need_it_and_asks_no_change_in_Elsa_3()
    {
        var item = Reusable(
            new Elsa3Activity { Id = "Correlate", NodeId = "Workflow1:Correlate", Name = "Correlate", Type = "Elsa.Correlate" },
            new Elsa3Activity { Id = "SetVerdict", NodeId = "Workflow1:SetVerdict", Name = "SetVerdict", Type = "Elsa.SetOutput" },
            new Elsa3Activity { Id = "SetName", NodeId = "Workflow1:SetName", Name = "SetName", Type = "Elsa.SetName" });
        var state = Refused(item, ConsumerDiagnostic(RuntimeConsumerRefusal.SchemaUnsupported, "intrinsic", "1"));
        var recorder = new GraphPublishDiagnosticRecorder();
        recorder.RecordBodySteps(ReusableActivityImportIdentity.ActivityDraft(item.Definition.Id, 0),
        [
            new RecordedBodyStep("Workflow1:Correlate", "elsa.intrinsic.set-correlation-id@1"),
            new RecordedBodyStep("Workflow1:SetVerdict", "elsa.intrinsic.set-output@1"),
            new RecordedBodyStep("Workflow1:SetName", "elsa.intrinsic.set-instance-name@1")
        ]);

        var definition = Assert.Single(Collect(item, state, recorder).Definitions);

        var findings = definition.Findings.Where(finding => finding.Code == RuntimeConsumerRefusal.SchemaUnsupported).ToArray();
        Assert.Equal(["Workflow1:Correlate", "Workflow1:SetName"], findings.Select(finding => finding.NodeId));
        Assert.Equal(["$.root.activities[2]", "$.root.activities[4]"], findings.Select(finding => finding.Path));
        Assert.Contains("cannot run this step inside a reusable workflow: it sets the correlation id (Correlate).", findings[0].Message, StringComparison.Ordinal);
        Assert.Contains("it sets the instance name (Set Name).", findings[1].Message, StringComparison.Ordinal);
        Assert.All(findings, finding =>
        {
            Assert.EndsWith(ConsumerMessage, finding.Message, StringComparison.Ordinal);
            Assert.Equal(RuntimeConsumerRefusal.Guidance, finding.Guidance);
            Assert.Equal("none", ReportBuilder.Classify(finding).Remedy);
        });
        // Publishing stopped once.
        Assert.Equal([true, false], findings.Select(finding => finding.PublishStoppedHere));
    }

    [Theory]
    // The steps are not known.
    [InlineData("intrinsic", "1", false)]
    // Another schema, or another consumer, than the recorded step needs: no step is named for it.
    [InlineData("intrinsic", "3", true)]
    [InlineData("acme.consumer", "1", true)]
    public void A_refusal_for_a_part_the_host_lacks_says_so_in_general_when_no_step_can_be_named(string consumer, string schema, bool recorded)
    {
        var item = Reusable(new Elsa3Activity { Id = "Correlate", NodeId = "Workflow1:Correlate", Name = "Correlate", Type = "Elsa.Correlate" });
        var state = Refused(item, ConsumerDiagnostic(RuntimeConsumerRefusal.Missing, consumer, schema));
        var recorder = new GraphPublishDiagnosticRecorder();
        if (recorded)
            recorder.RecordBodySteps(ReusableActivityImportIdentity.ActivityDraft(item.Definition.Id, 0),
                [new RecordedBodyStep("Workflow1:Correlate", "elsa.intrinsic.set-correlation-id@1")]);

        var definition = Assert.Single(Collect(item, state, recorder).Definitions);

        var finding = Assert.Single(definition.Findings, finding => finding.Code == RuntimeConsumerRefusal.Missing);
        Assert.Null(finding.NodeId);
        Assert.StartsWith(RuntimeConsumerRefusal.GeneralText, finding.Message, StringComparison.Ordinal);
        Assert.EndsWith(ConsumerMessage, finding.Message, StringComparison.Ordinal);
        Assert.Equal(RuntimeConsumerRefusal.Guidance, finding.Guidance);
        Assert.True(finding.PublishStoppedHere);
        Assert.Equal("none", ReportBuilder.Classify(finding).Remedy);
    }

    // The conversion adds steps of its own to a body (an output's start value is a Set Output the author never wrote).
    // Such a step is not named: the report names only steps the Elsa 3 source holds.
    [Fact]
    public void A_step_the_conversion_added_to_the_body_is_not_named()
    {
        var item = Reusable(new Elsa3Activity { Id = "SetVerdict", NodeId = "Workflow1:SetVerdict", Name = "SetVerdict", Type = "Elsa.SetOutput" });
        var state = Refused(item, ConsumerDiagnostic(RuntimeConsumerRefusal.SchemaUnsupported, "intrinsic", "2"));
        var recorder = new GraphPublishDiagnosticRecorder();
        recorder.RecordBodySteps(ReusableActivityImportIdentity.ActivityDraft(item.Definition.Id, 0),
        [
            new RecordedBodyStep("acme-initial-output-1", "elsa.intrinsic.set-output@1"),
            new RecordedBodyStep("Workflow1:SetVerdict", "elsa.intrinsic.set-output@1")
        ]);

        var definition = Assert.Single(Collect(item, state, recorder).Definitions);

        var finding = Assert.Single(definition.Findings, finding => finding.Code == RuntimeConsumerRefusal.SchemaUnsupported);
        Assert.Equal("Workflow1:SetVerdict", finding.NodeId);
        Assert.True(finding.PublishStoppedHere);
    }

    // The words promise nothing about when a host will have the part, and ask for no change in the definition.
    [Fact]
    public void The_guidance_for_a_part_the_host_lacks_asks_no_change_and_promises_no_version_or_date()
    {
        var text = RuntimeConsumerRefusal.Guidance + RuntimeConsumerRefusal.GeneralText + RuntimeConsumerRefusal.StepText("sets a variable (Set Variable)", "");

        Assert.Contains("No change in the Elsa 3 workflow lifts this", text, StringComparison.Ordinal);
        Assert.Contains("Leave the definition as it is", text, StringComparison.Ordinal);
        Assert.Contains("stays blocked", text, StringComparison.Ordinal);
        foreach (var promise in new[] { "version", "release", "soon", "yet", "next", "later", "will " })
            Assert.DoesNotContain(promise, text, StringComparison.OrdinalIgnoreCase);
    }

    // The table carries the same words for a path that reports the code without its message.
    [Theory]
    [InlineData(RuntimeConsumerRefusal.SchemaUnsupported)]
    [InlineData(RuntimeConsumerRefusal.Missing)]
    public void A_part_the_host_lacks_is_listed_with_no_remedy_in_the_definition(string code)
    {
        var finding = ReportBuilder.Classify(new CollectedFinding(code, FindingSeverity.Error, FindingStage.Publish, null, null, "any", null));

        Assert.Equal("none", finding.Remedy);
        Assert.Equal(RuntimeConsumerRefusal.GeneralText, finding.Message);
        Assert.Equal(RuntimeConsumerRefusal.Guidance, finding.Guidance);
    }

    [Fact]
    public async Task A_graph_compilation_records_the_built_in_steps_of_the_body_also_when_it_succeeds()
    {
        var recorder = new GraphPublishDiagnosticRecorder();
        var registry = new RecordingCompilerRegistry(new Registry(new Compiler(ReusableActivityImportDrafts.GraphProviderKey)),
            [new Compiler(ReusableActivityImportDrafts.GraphProviderKey)], recorder);
        using var payload = JsonDocument.Parse("""
            { "body": { "nodes": [
              { "nodeId": "Workflow1:Script", "activityVersionId": "acme.script@1" },
              { "nodeId": "Workflow1:Loop", "activityVersionId": "acme.loop@1", "structure": { "body": [
                { "nodeId": "Workflow1:Correlate", "activityVersionId": "elsa.intrinsic.set-correlation-id@1" } ] } },
              { "nodeId": "Workflow1:SetVerdict", "activityVersionId": "elsa.intrinsic.set-output@1" } ] } }
            """);
        var request = new ActivityTemplateCompilationRequest("acme-activity", "acme.activity", "draft-1", 1, "1.0.0", null!,
            new ActivityProviderManifest(ReusableActivityImportDrafts.GraphProviderKey, "1", payload.RootElement.Clone()), [], "fingerprint");

        await registry.Resolve(ReusableActivityImportDrafts.GraphProviderKey, "1").CompileAsync(request);

        Assert.Equal(
        [
            new RecordedBodyStep("Workflow1:Correlate", "elsa.intrinsic.set-correlation-id@1"),
            new RecordedBodyStep("Workflow1:SetVerdict", "elsa.intrinsic.set-output@1")
        ], recorder.BodySteps("draft-1"));
    }

    private const string ConsumerMessage = "Required Runtime consumer 'intrinsic' schema '1' is unavailable.";

    private static ActivityDiagnostic ConsumerDiagnostic(string code, string consumer, string schema) =>
        new(code, ActivityDiagnosticSeverity.Error, ConsumerMessage, new ActivityDiagnosticSubject("ActivityVersion", "version"),
            Remediation: "Deploy and register a Runtime consumer that supports the exact schema before publication.",
            Metadata: new Dictionary<string, string>(StringComparer.Ordinal) { ["consumerKey"] = consumer, ["schemaVersion"] = schema });

    private static ReusableActivityPublicationState Refused(ExportItem item, ActivityDiagnostic diagnostic) =>
        new("acme-activity", item.Definition.Id, ReusableActivityPublicationStatus.Refused, diagnostic.Code, [diagnostic]);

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
