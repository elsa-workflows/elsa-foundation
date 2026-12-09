using Elsa.Activities.Design.Core.Models;
using Elsa.Expressions.Core.Models;
using Elsa.Persistence.Core.Models;
using Elsa.Workflows.Design.Validations.Core.Contracts;
using Elsa.Workflows.Design.Validations.Core.Models;
using Elsa.Workflows.Publishing.Core.Models;
using Elsa.Workflows.Publishing.Exceptions;
using Elsa.Workflows.Publishing.Handlers;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa3.Activities.Design.Import.Models;
using Elsa3.Activities.Design.Import.Reconciliation.Models;
using Elsa3.Activities.Design.Import.Reconciliation.Services;
using Elsa3.Migration.Tooling;
using Elsa3.Migration.Tooling.Report;
using Elsa3.Models;

namespace Elsa3.Migration.Tests;

/// <summary>
/// #6315: a workflow publication failure always says why in the report: by its diagnostics or its compilation refusal,
/// with Elsa 4's own message (spec 1237 Q14), or as the dependency on a dispatched workflow that was not published.
/// </summary>
public sealed class PublishFailureFindingsTests
{
    private const string Sentinel = "SENTINEL-1237";

    [Fact]
    public void A_failure_with_diagnostics_reports_each_diagnostic_with_its_message_and_no_bare_publish_failure()
    {
        var failure = new ExpressionPublicationValidationException(new ExpressionDraftValidationResult(ExpressionDraftValidationState.Errors,
            [new ExpressionDiagnostic("JS0001", ExpressionDiagnosticSeverity.Error, $"quotes {Sentinel}", "rev", AuthoredPath: "$.root.activities[0]")]));

        var report = Build(Collect([Workflow("w")], [Failed("w", failure)]));

        var finding = Assert.Single(Definition(report, "w").Findings, finding => finding.Severity == "error");
        Assert.Equal(("JS0001", "publish", "$.root.activities[0]", true), (finding.Code, finding.Stage, finding.Path, finding.PublishStoppedHere));
        Assert.Equal($"quotes {Sentinel}", finding.Message);
    }

    [Fact]
    public void A_coded_compilation_refusal_reports_its_code_node_and_message()
    {
        var failure = Compilation("VF-ACT-014: Activity node 'n7' input 'Amount' has a default and must be optional.");

        var report = Build(Collect([Workflow("w")], [Failed("w", failure)]));

        var finding = Assert.Single(Definition(report, "w").Findings);
        Assert.Equal(("VF-ACT-014", "publish", "n7", true), (finding.Code, finding.Stage, finding.NodeId, finding.PublishStoppedHere));
        Assert.Equal("Activity node 'n7' input 'Amount' has a default and must be optional.", finding.Message);
        Assert.Equal(Elsa3MigrationRun.CompileRefusalGuidance, finding.Guidance);
        Assert.Equal(("mustFix", "patch-definition"), (finding.Category, finding.Remedy));
    }

    [Fact]
    public void A_compilation_refusal_without_a_code_reports_its_message_under_a_tooling_code()
    {
        var failure = Compilation("Workflow output 'Total' must target a declared workflow variable using a Variable reference.");

        var report = Build(Collect([Workflow("w")], [Failed("w", failure)]));

        var finding = Assert.Single(Definition(report, "w").Findings);
        Assert.Equal(Elsa3MigrationToolingCodes.CompileRefused, finding.Code);
        Assert.Equal("Workflow output 'Total' must target a declared workflow variable using a Variable reference.", finding.Message);
        Assert.True(finding.PublishStoppedHere);
        Assert.DoesNotContain(Elsa3ReconciliationDiagnosticCodes.PublishFailed, Definition(report, "w").Findings.Select(item => item.Code));
    }

    [Fact]
    public void A_data_reference_refusal_reports_each_reference_with_its_rule_node_and_message()
    {
        var rejection = new ActivityDataSelectionRejectedException([
            new ValidationError("n4/inputs/Body", "VF-STATE-001", "Input 'Body' reads variable 'Missing', which is not declared."),
            new ValidationError("$activity", "ActivityDataSelection/ContractSchema", "The activity contract schema is unsupported."),
            new ValidationError("root/variables", "VF-STATE-002", "Workflow outputs require an inline leaf.")]);
        var failure = Compilation(rejection.Message, rejection);

        var findings = Definition(Build(Collect([Workflow("w")], [Failed("w", failure)])), "w").Findings;

        var first = findings.Single(finding => finding.Code == "VF-STATE-001");
        Assert.Equal(("n4", true), (first.NodeId, first.PublishStoppedHere));
        Assert.Equal("Input 'Body' reads variable 'Missing', which is not declared. (Elsa 4 path: n4/inputs/Body)", first.Message);
        var second = findings.Single(finding => finding.Code == "ActivityDataSelection/ContractSchema");
        Assert.Null(second.NodeId);
        Assert.Null(second.PublishStoppedHere);
        var rootLevel = findings.Single(finding => finding.Code == "VF-STATE-002");
        Assert.Null(rootLevel.NodeId);
        Assert.EndsWith("(Elsa 4 path: root/variables)", rootLevel.Message, StringComparison.Ordinal);
        Assert.Equal(3, findings.Count);
    }

    [Fact]
    public void An_unknown_failure_still_reports_the_bare_publish_failure_with_its_fixed_text()
    {
        var report = Build(Collect([Workflow("w")], [Failed("w", new InvalidOperationException(Sentinel))]));

        var finding = Assert.Single(Definition(report, "w").Findings);
        Assert.Equal(Elsa3ReconciliationDiagnosticCodes.PublishFailed, finding.Code);
        Assert.DoesNotContain(Sentinel, finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_dispatch_target_that_was_not_published_blocks_the_dispatcher_and_is_its_root()
    {
        var targetFailure = Compilation("VF-AUTH-013: Activity node 'n2' (Acme.Step) has no 'Done' outcome.");
        var dispatchFailure = Compilation("DispatchWorkflow node 'd1' target 'target' must resolve to exactly one accessible live Published artifact.",
            new WorkflowExecutableTargetNotPublishedException("d1", "target", "DispatchWorkflow node 'd1' target 'target' must resolve to exactly one accessible live Published artifact."));

        var report = Build(Collect([Workflow("target"), Workflow("caller")], [Failed("target", targetFailure), Failed("caller", dispatchFailure)]));

        var caller = Definition(report, "caller");
        Assert.Equal(["target-v1"], caller.BlockedBy);
        var finding = Assert.Single(caller.Findings);
        Assert.Equal((Elsa3MigrationToolingCodes.DispatchTargetNotPublished, "d1", null), (finding.Code, finding.NodeId, finding.PublishStoppedHere));
        Assert.Contains("blockedBy", finding.Message, StringComparison.Ordinal);
        Assert.Empty(Definition(report, "target").BlockedBy);
        Assert.Equal(1, report.Summary.BlockedByDependency);
    }

    [Fact]
    public void A_dispatch_target_outside_the_run_leaves_blocked_by_empty_and_publish_stopped_here()
    {
        var dispatchFailure = Compilation("dispatch refused",
            new WorkflowExecutableTargetNotPublishedException("d1", "elsewhere", "dispatch refused"));

        var report = Build(Collect([Workflow("caller")], [Failed("caller", dispatchFailure)]));

        var caller = Definition(report, "caller");
        Assert.Empty(caller.BlockedBy);
        var finding = Assert.Single(caller.Findings);
        Assert.Equal((Elsa3MigrationToolingCodes.DispatchTargetNotPublished, true), (finding.Code, finding.PublishStoppedHere));
    }

    [Fact]
    public void A_workflow_that_dispatches_itself_is_refused_by_its_own_message()
    {
        var report = Build(Collect([Workflow("loop")], [Failed("loop", Unpublished("d1", "loop"))]));

        var loop = Definition(report, "loop");
        Assert.Empty(loop.BlockedBy);
        var finding = Assert.Single(loop.Findings);
        Assert.Equal((Elsa3MigrationToolingCodes.CompileRefused, "d1", true), (finding.Code, finding.NodeId, finding.PublishStoppedHere));
        Assert.Equal(DispatchMessage("d1", "loop"), finding.Message);
    }

    [Fact]
    public void Workflows_that_dispatch_each_other_are_each_refused_by_their_own_message_and_are_their_own_roots()
    {
        var report = Build(Collect([Workflow("a"), Workflow("b"), Workflow("c")],
            [Failed("a", Unpublished("da", "b")), Failed("b", Unpublished("db", "a")), Failed("c", Unpublished("dc", "a"))]));

        foreach (var id in new[] { "a", "b" })
        {
            var cyclic = Definition(report, id);
            Assert.Empty(cyclic.BlockedBy);
            var finding = Assert.Single(cyclic.Findings);
            Assert.Equal((Elsa3MigrationToolingCodes.CompileRefused, true), (finding.Code, finding.PublishStoppedHere));
        }

        // A workflow that waits on a member of the cycle is blocked by it.
        var c = Definition(report, "c");
        Assert.Equal(["a-v1"], c.BlockedBy);
        Assert.Equal(Elsa3MigrationToolingCodes.DispatchTargetNotPublished, Assert.Single(c.Findings).Code);
    }

    [Fact]
    public void A_refusal_for_a_target_that_did_publish_is_not_a_dependency()
    {
        var published = new Elsa3WorkflowPublication(Version("target"), WorkflowPublicationStatus.Published, null, null);

        var report = Build(Collect([Workflow("target"), Workflow("caller")], [published, Failed("caller", Unpublished("d1", "target"))]));

        var caller = Definition(report, "caller");
        Assert.Empty(caller.BlockedBy);
        var finding = Assert.Single(caller.Findings);
        Assert.Equal((Elsa3MigrationToolingCodes.CompileRefused, true), (finding.Code, finding.PublishStoppedHere));
    }

    private static string DispatchMessage(string node, string target) =>
        $"DispatchWorkflow node '{node}' target '{target}' must resolve to exactly one accessible live Published artifact.";

    private static WorkflowExecutableCompilationException Unpublished(string node, string target) =>
        Compilation(DispatchMessage(node, target), new WorkflowExecutableTargetNotPublishedException(node, target, DispatchMessage(node, target)));

    private static WorkflowExecutableCompilationException Compilation(string message, Exception? inner = null) =>
        new("definition", "version", message, inner ?? new ArgumentException(message));

    // The Elsa 4 host refuses to serve a workflow it cannot run (definition_unsupported). Its message names the step and
    // says why; the report keeps both, where it used to say only that the message was withheld.
    [Theory]
    [InlineData("binding-unsupported: Node 'AcmeFinish' (Workflow1:Finish1), input 'outcome': Finish needs a literal, non-blank 'outcome'. Type the value in.",
        "Workflow1:Finish1", "Node 'AcmeFinish' (Workflow1:Finish1), input 'outcome': Finish needs a literal, non-blank 'outcome'. Type the value in.")]
    [InlineData("activity-unsupported: Node 'Workflow1:Bulk1': Bulk Dispatch does not run on this host in release 1. Remove the node.",
        "Workflow1:Bulk1", "Node 'Workflow1:Bulk1': Bulk Dispatch does not run on this host in release 1. Remove the node.")]
    // The host writes a step's name as it is: a quote in it does not hide the node.
    [InlineData("binding-unsupported: Node 'Acme's order' (Workflow1:Finish1), input 'outcome': Finish needs a literal 'outcome'.",
        "Workflow1:Finish1", "Node 'Acme's order' (Workflow1:Finish1), input 'outcome': Finish needs a literal 'outcome'.")]
    // A step without a name: a quoted word and brackets later in the reason are not the node.
    [InlineData("activity-unsupported: Node 'Workflow1:Bulk1': the value 'acme' (text): is not a list.",
        "Workflow1:Bulk1", "Node 'Workflow1:Bulk1': the value 'acme' (text): is not a list.")]
    // A message in another form keeps its text and names no node.
    [InlineData("The host did not accept the workflow.", null, "The host did not accept the workflow.")]
    public void A_workflow_the_host_refuses_to_serve_is_reported_with_the_hosts_message_at_the_step(string hostMessage, string? nodeId, string text)
    {
        var failure = new PublicationActivationException(new PublicationFailure(PublicationFailureCodes.DefinitionUnsupported, hostMessage));

        var finding = Assert.Single(Definition(Build(Collect([Workflow("acme-order")], [Failed("acme-order", failure)])), "acme-order").Findings);

        Assert.Equal(("definition_unsupported", nodeId, text), (finding.Code, finding.NodeId, finding.Message));
        Assert.Equal(HostRefusal.Guidance, finding.Guidance);
        Assert.Equal("mustFix", finding.Category);
        Assert.True(finding.PublishStoppedHere);
        Assert.NotEqual(Elsa3MigrationCodeTable.UnlistedText, finding.Message);
    }

    // Any other activation failure, and one without a message, is reported by its code as before.
    [Fact]
    public void An_activation_failure_that_is_no_host_refusal_is_reported_by_its_code()
    {
        var failure = new PublicationActivationException(new PublicationFailure(PublicationFailureCodes.SlotRevisionConflict, "The publication slot revision changed."));

        var finding = Assert.Single(Definition(Build(Collect([Workflow("acme-order")], [Failed("acme-order", failure)])), "acme-order").Findings);

        Assert.Equal(PublicationFailureCodes.SlotRevisionConflict, finding.Code);
        Assert.Equal(Elsa3MigrationCodeTable.UnlistedText, finding.Message);
    }

    private static Elsa3WorkflowPublication Failed(string id, Exception failure) =>
        new(Version(id), WorkflowPublicationStatus.Failed, null, failure);

    private static ReusableActivityImportedWorkflowVersion Version(string id) => new($"{id}-v1", id, $"wfv-{id}", "1.0.0");

    private static ExportItem Workflow(string id) =>
        new($"{id}.json", new Elsa3WorkflowDefinition { Id = $"{id}-v1", DefinitionId = id, Name = id, Version = 1, IsPublished = true, IsLatest = true });

    /// <summary>As the import run reports it: a failed publication is also a <c>ELS3-RECONCILE-PUBLISH-FAILED</c> skip.</summary>
    private static CollectedRun Collect(
        IReadOnlyList<ExportItem> items,
        IReadOnlyList<Elsa3WorkflowPublication> publications)
    {
        var planItems = items.Select(item => new ReusableActivityImportItem(
            item.Definition.DefinitionId, item.Definition.Id, 1, "fingerprint", false,
            item.Definition.DefinitionId, $"wfv-{item.Definition.DefinitionId}", null, null, null, [], [], [], [])).ToArray();
        var skips = publications.Where(publication => publication.Status == WorkflowPublicationStatus.Failed)
                .Select(publication => new Elsa3SkippedItem(Elsa3ReconciliationDiagnosticCodes.PublishFailed, $"{publication.Workflow.WorkflowDefinitionId}.json",
                    publication.Workflow.WorkflowDefinitionId, 1, "the warning before this one says why", SourceVersionId: publication.Workflow.SourceVersionId))
                .ToArray();
        var result = new Elsa3ImportRunResult(new PersistenceScope(PersistenceScope.DefaultValue), planItems, skips, [], publications, [], null, [], []);
        return Elsa3MigrationRun.Collect(new VersionSelectionResult(items, [], []), [result]);
    }

    private static MigrationReport Build(CollectedRun run) =>
        ReportBuilder.Build(new ReportInput("assess", "0", false, null, run.Definitions, [], [], run.RunFindings, [], [], [], true));

    private static ReportDefinition Definition(MigrationReport report, string id) =>
        report.Definitions.Single(definition => definition.DefinitionId == id);
}
