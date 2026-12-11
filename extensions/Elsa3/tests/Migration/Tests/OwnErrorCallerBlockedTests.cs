using Elsa.Persistence.Core.Models;
using Elsa3.Activities.Design.Import.Models;
using Elsa3.Activities.Design.Import.Reconciliation.Models;
using Elsa3.Activities.Design.Import.Reconciliation.Services;
using Elsa3.Migration.Tooling;
using Elsa3.Migration.Tooling.Report;
using Elsa3.Models;

namespace Elsa3.Migration.Tests;

/// <summary>
/// A definition the import leaves out for an error of its own is never tested against the reusables it uses, so the
/// import names no blocker for it. The report names each reusable of the run that is refused or not published as
/// blocking it too: the first run then shows it, and not only the run after the definition's own findings are fixed.
/// </summary>
public sealed class OwnErrorCallerBlockedTests
{
    private const string Blocked = "ELS3-RECONCILE-BLOCKED-BY-DEPENDENCY";
    private const string OwnError = "ELS3-ACME-OWN-ERROR";

    [Fact]
    public void A_caller_left_out_for_its_own_error_is_also_blocked_by_the_refused_reusable_it_uses()
    {
        var run = Collect(reusableSkipped: true);

        var caller = run.Definitions.Single(definition => definition.DefinitionId == "acme-caller");
        Assert.Equal(["acme-check-v1"], caller.BlockedBy);
        Assert.Single(caller.Findings, finding => finding.Code == Blocked);
        Assert.Contains(caller.Findings, finding => finding.Code == OwnError);
        Assert.Empty(run.Definitions.Single(definition => definition.DefinitionId == "acme-check").BlockedBy);
    }

    [Fact]
    public void A_caller_left_out_for_its_own_error_is_not_blocked_by_a_reusable_that_imports()
    {
        var run = Collect(reusableSkipped: false);

        var caller = run.Definitions.Single(definition => definition.DefinitionId == "acme-caller");
        Assert.Empty(caller.BlockedBy);
        Assert.DoesNotContain(caller.Findings, finding => finding.Code == Blocked);
    }

    // A reusable that was imported and not published because a reusable it uses was not: its own publish finding says
    // so. A second refused reusable it uses is named under blockedBy, without a second finding for the same cause.
    [Fact]
    public void A_reusable_not_published_for_one_dependency_names_the_other_without_a_second_finding()
    {
        var first = Item("acme-first", usableAsActivity: true);
        var second = Item("acme-second", usableAsActivity: true);
        var outer = Item("acme-outer", usableAsActivity: true);
        var plan = new[]
        {
            Plan(first, true, []), Plan(second, true, []),
            Plan(outer, true,
            [
                new ReusableActivityDependency(outer.Definition.Id, "acme-first", first.Definition.Id, "acme-first-activity-v1", "Workflow1:UseFirst"),
                new ReusableActivityDependency(outer.Definition.Id, "acme-second", second.Definition.Id, "acme-second-activity-v1", "Workflow1:UseSecond")
            ])
        };
        var states = new[]
        {
            new ReusableActivityPublicationState("acme-first-activity-v1", first.Definition.Id, ReusableActivityPublicationStatus.Refused, OwnError, []),
            new ReusableActivityPublicationState("acme-second-activity-v1", second.Definition.Id, ReusableActivityPublicationStatus.Refused, OwnError, []),
            new ReusableActivityPublicationState("acme-outer-activity-v1", outer.Definition.Id, ReusableActivityPublicationStatus.NotPublishedDependency, null, [])
                { BlockedBy = "acme-first-activity-v1" }
        };
        var result = new Elsa3ImportRunResult(new PersistenceScope(PersistenceScope.DefaultValue), plan, [], states, [], [], null, [], []);

        var run = Elsa3MigrationRun.Collect(new VersionSelectionResult([first, second, outer], [], []), [result], new GraphPublishDiagnosticRecorder());

        var definition = run.Definitions.Single(item => item.DefinitionId == "acme-outer");
        Assert.Equal(["acme-first-v1", "acme-second-v1"], definition.BlockedBy);
        Assert.Single(definition.Findings, finding => finding.Code == Blocked || finding.Code == ReusableActivityImportDiagnosticCodes.DependencyNotPublished);
    }

    private static CollectedRun Collect(bool reusableSkipped)
    {
        var reusable = Item("acme-check", usableAsActivity: true);
        var caller = Item("acme-caller", usableAsActivity: false);
        var plan = new[]
        {
            Plan(reusable, true, []),
            Plan(caller, false, [new ReusableActivityDependency(caller.Definition.Id, "acme-check", reusable.Definition.Id, "acme-check-activity-v1", "Workflow1:UseCheck")])
        };
        var skips = new List<Elsa3SkippedItem> { Skip(caller) };
        if (reusableSkipped)
            skips.Add(Skip(reusable));
        var result = new Elsa3ImportRunResult(new PersistenceScope(PersistenceScope.DefaultValue), plan, skips, [], [], [], null, [], []);
        return Elsa3MigrationRun.Collect(new VersionSelectionResult([reusable, caller], [], []), [result], new GraphPublishDiagnosticRecorder());
    }

    private static Elsa3SkippedItem Skip(ExportItem item) =>
        new(OwnError, item.File, item.Definition.DefinitionId, 1, "cause", SourceVersionId: item.Definition.Id);

    private static ReusableActivityImportItem Plan(ExportItem item, bool reusable, IReadOnlyList<ReusableActivityDependency> dependencies) =>
        new(item.Definition.DefinitionId, item.Definition.Id, 1, "fingerprint", reusable,
            reusable ? null : $"wf-{item.Definition.DefinitionId}", reusable ? null : $"wfv-{item.Definition.DefinitionId}", null, null, null, dependencies, [], [], []);

    private static ExportItem Item(string definitionId, bool usableAsActivity) =>
        new($"{definitionId}.json", new Elsa3WorkflowDefinition
        {
            Id = $"{definitionId}-v1", DefinitionId = definitionId, Name = definitionId, Version = 1, IsPublished = true, IsLatest = true,
            Options = new() { UsableAsActivity = usableAsActivity },
            Root = new Elsa3Activity { Id = "Flowchart1", NodeId = "Workflow1:Flowchart1", Name = "Flowchart1", Type = "Elsa.Flowchart", Activities = [] }
        });
}
