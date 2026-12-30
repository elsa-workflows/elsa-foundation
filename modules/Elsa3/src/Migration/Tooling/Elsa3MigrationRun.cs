using Elsa.Activities.Design.Core.Models;
using Elsa.Workflows.Design.Validations.Core.Models;
using Elsa.Workflows.Publishing.Core.Models;
using Elsa.Workflows.Publishing.Handlers;
using Elsa.Workflows.Publishing.Exceptions;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa3.Activities.Design.Import.Contracts;
using Elsa3.Activities.Design.Import.Models;
using Elsa3.Activities.Design.Import.Services;
using Elsa3.Activities.Design.Import.Reconciliation.Exceptions;
using Elsa3.Activities.Design.Import.Reconciliation.Models;
using Elsa3.Activities.Design.Import.Reconciliation.Services;
using Elsa3.Migration.Tooling.Report;
using Elsa3.Models;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa3.Migration.Tooling;

/// <summary>What one run returned to the CLI (contracts/cli.md).</summary>
/// <param name="ExitCode">0 or 1 with a report, 2 when refused.</param>
/// <param name="OutputPath">The output folder as it was given.</param>
/// <param name="Refusal">The refusal, on exit 2.</param>
/// <param name="SuspectedSecrets">How many findings the report lists under <c>suspectedSecrets</c>.</param>
internal sealed record MigrationRunResult(int ExitCode, string OutputPath, MigrationRefusal? Refusal, int SuspectedSecrets = 0);

/// <summary>
/// The migration pipeline the CLI calls in process (spec 1237 T008, T018): validate the request and read the export before
/// anything is composed, select the versions, compose the migration host's shell, run the shared Elsa 3 import and
/// publish, export what was published, build the redacted report and swap the output into <c>--out</c>.
/// </summary>
internal static class Elsa3MigrationRun
{
    /// <summary>The exit code of a refused run.</summary>
    public const int RefusedExitCode = 2;

    /// <summary>The source id the run imports under; it names the collection and the operation keys.</summary>
    public const string SourceId = "elsa3-migration";

    public static async Task<MigrationRunResult> RunAsync(MigrationRequest request, HostWiring wiring, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(wiring);

        if (request.Validate() is { } invalid)
            return Refused(request, invalid);

        // The export is read before anything is composed or created, so an input refusal leaves --out as it was.
        var (export, inputRefusal) = ExportInputReader.Read(request.ExportPath, Path.GetFullPath(request.OutputPath));
        if (inputRefusal is not null)
            return Refused(request, inputRefusal);

        var selection = VersionSelection.Select(export!.Items, request.AllVersions);
        var (composition, compositionRefusal) = await MigrationComposition.ComposeAsync(request.Command, wiring, cancellationToken, sourceTimeZone: request.SourceTimeZone, sourceHttpTimeout: request.SourceHttpTimeout);
        if (compositionRefusal is not null)
            return Refused(request, compositionRefusal);

        await using (composition!)
        {
            OutputSwap swap;
            try
            {
                swap = OutputSwap.Begin(request.OutputPath);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
            {
                return Refused(request, new(MigrationRefusal.Arguments, "The --out folder could not be created or written; pass a folder that the user who runs the migration may write to."));
            }

            using (swap)
            {
                var report = await MigrateAsync(request, export, selection, composition!, swap.StagingFolder, cancellationToken);
                var json = ReportJson.Serialize(report);
                try
                {
                    await File.WriteAllBytesAsync(Path.Combine(swap.StagingFolder, OutputSwap.ReportJsonName), json, cancellationToken);
                    await File.WriteAllBytesAsync(Path.Combine(swap.StagingFolder, OutputSwap.ReportHtmlName), ReportHtml.Render(json), cancellationToken);
                    swap.Commit();
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    // The swap puts the previous output back, or keeps it in its staging folder when it cannot.
                    return Refused(request, new(MigrationRefusal.Arguments,
                        "The output could not be written into the --out folder; its previous content was put back or kept in the staging folder."));
                }

                return new MigrationRunResult(report.ExitCode, request.OutputPath, null, report.SuspectedSecrets.Findings.Count);
            }
        }
    }

    /// <summary>Runs the import and the export in the composed shell, and builds the report.</summary>
    private static async Task<MigrationReport> MigrateAsync(
        MigrationRequest request,
        ExportInput export,
        VersionSelectionResult selection,
        MigrationComposition composition,
        string stagingFolder,
        CancellationToken cancellationToken)
    {
        await using var scope = composition.Shell.BeginScope();
        var services = scope.ServiceProvider;
        var inputs = selection.Selected.Select(item => new Elsa3InputItem(item.File, item.Definition)).ToArray();
        var results = await services.GetRequiredService<Elsa3ImportRun>().RunAsync(new Elsa3ImportRunRequest(SourceId, inputs) { AnalyzeBlockedItems = true, AlsoAsWorkflow = request.AlsoAsWorkflow }, cancellationToken);

        var collected = Collect(selection, results, services.GetService<GraphPublishDiagnosticRecorder>());
        var exported = await MigratedExporter.ExportAsync(services, collected.Candidates, Path.Combine(stagingFolder, OutputSwap.MigratedName), cancellationToken);

        var definitions = collected.Definitions
            .Select(definition => definition with
            {
                ExportedTo = exported.ExportedTo.GetValueOrDefault(definition.SourceVersionId)
            })
            .ToArray();
        var converted = selection.Selected.Where(item => !collected.ConversionRefused.Contains(item.Definition.Id)).Select(item => item.Definition).ToArray();
        var facts = composition.Facts;

        return ReportBuilder.Build(new ReportInput(
            request.CommandName,
            request.ToolVersion,
            request.AllVersions,
            request.SourceTimeZone,
            definitions,
            selection.NotConverted,
            MissingTargetDetector.Detect(converted, export.Items.Select(item => item.Definition)),
            collected.RunFindings,
            export.InputFindings,
            facts.Features,
            facts.SettingKeys,
            facts.PersistenceOverridden)
        {
            ComputedTargets = MissingTargetDetector.ComputedTargets(converted),
            SuspectedSecrets = export.SuspectedSecrets,
            SourceHttpTimeout = request.SourceHttpTimeout,
            AlsoAsWorkflow = request.AlsoAsWorkflow
        });
    }

    /// <summary>The run's findings per selected definition version, its run-level findings and what can be exported.</summary>
    /// <param name="graphDiagnostics">What the graph provider itself reported for the reusables it could not compile, when the run kept it.</param>
    internal static CollectedRun Collect(VersionSelectionResult selection, IReadOnlyList<Elsa3ImportRunResult> results, GraphPublishDiagnosticRecorder? graphDiagnostics = null)
    {
        var planItems = results.SelectMany(result => result.PlanItems)
            .GroupBy(item => item.SourceVersionId, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
        // Keyed by file too: two inputs of the same version (a duplicate-input skip) each get their own skip.
        // Each persistence scope reports the same selection again, so a skip repeated across scopes is one skip; the
        // duplicate-input skips of one scope are taken from the first scope only, one per input.
        var duplicateInputs = results.Take(1).SelectMany(result => result.Skipped)
            .Where(skip => skip.Code == Elsa3ReconciliationDiagnosticCodes.DuplicateInput);
        var otherSkips = results.SelectMany(result => result.Skipped)
            .Where(skip => skip.Code != Elsa3ReconciliationDiagnosticCodes.DuplicateInput)
            .DistinctBy(skip => (skip.Code, skip.SourceVersionId, skip.FilePath, skip.BlockedBy));
        var skips = duplicateInputs.Concat(otherSkips)
            .Where(skip => skip.SourceVersionId is not null)
            .ToLookup(skip => (skip.SourceVersionId!, skip.FilePath));
        var reusables = results.SelectMany(result => result.ReusablePublications)
            .GroupBy(state => state.SourceVersionId, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Last(), StringComparer.Ordinal);
        // A publication state names the dependency that blocked it by its imported activity version id; the report names
        // definitions by their Elsa 3 source version id.
        var sourceOfActivityVersion = reusables.Values
            .GroupBy(state => state.ActivityDefinitionVersionId, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First().SourceVersionId, StringComparer.Ordinal);
        var workflows = results.SelectMany(result => result.WorkflowPublications)
            .GroupBy(publication => publication.Workflow.SourceVersionId, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Last(), StringComparer.Ordinal);
        // A dispatch target is named by its workflow definition id, which an import keeps from Elsa 3; the report names
        // definitions by source version id: the version the run tried to publish, else the newest selected (#6315).
        var sourceOfWorkflowDefinition = selection.Selected
            .GroupBy(item => item.Definition.DefinitionId, StringComparer.Ordinal)
            .ToDictionary(
                group => group.Key,
                group => group
                    .OrderByDescending(item => workflows.TryGetValue(item.Definition.Id, out var publication) && publication.Status is not null)
                    .ThenByDescending(item => item.Definition.Version)
                    .First().Definition.Id,
                StringComparer.Ordinal);
        var dispatchBlockers = DispatchBlockers(workflows, sourceOfWorkflowDefinition);
        // Elsa 4 names a reusable activity by the definition id the import gave it; a finding names the Elsa 3 reusable
        // workflow it was imported from (#6477).
        var sourceNames = selection.Selected
            .GroupBy(item => item.Definition.Id, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First().Definition.Name, StringComparer.Ordinal);
        var reusableSources = planItems.Values
            .Where(item => item is { IsReusable: true, ActivityDefinitionId: not null })
            .GroupBy(item => item.ActivityDefinitionId!, StringComparer.Ordinal)
            // Elsa 4 keeps one definition id for every version of a reusable, so the newest selected version names it.
            .Select(group => (group.Key, Newest: group.OrderByDescending(item => item.SourceVersion).First()))
            .ToDictionary(
                entry => entry.Key,
                entry => new ReusableSource(entry.Newest.SourceDefinitionId, sourceNames.GetValueOrDefault(entry.Newest.SourceVersionId)),
                StringComparer.Ordinal);
        // Warnings of applied items, and the conversion diagnostics of items the apply refused or left out for a refused
        // dependency (their plan items carry none).
        var versionDiagnostics = results.SelectMany(result => result.Warnings.Concat(result.ApplyDiagnostics).Concat(result.BlockedDiagnostics)).ToArray();
        var refusals = results.Select(result => result.Refusal).OfType<Elsa3ImportRunRefusal>().ToArray();
        var refusedIds = refusals.SelectMany(refusal => refusal.UnappliedSourceVersionIds).ToHashSet(StringComparer.Ordinal);
        var noPublished = selection.NoPublishedVersion.ToHashSet(StringComparer.Ordinal);

        // A reusable of this run that the import left out, or that was imported and not published.
        var leftOut = skips.Where(group => group.Any(skip => skip.Code != Elsa3ReconciliationDiagnosticCodes.DuplicateInput))
            .Select(group => group.Key.Item1).ToHashSet(StringComparer.Ordinal);
        bool refusedOrNotPublished(string used) => reusables.TryGetValue(used, out var state)
            ? state.Status is not (ReusableActivityPublicationStatus.Published or ReusableActivityPublicationStatus.AlreadyPublished)
            : leftOut.Contains(used);

        var definitions = new List<CollectedDefinition>();
        var occurrences = new Dictionary<(string, string), int>();
        var conversionRefused = new HashSet<string>(StringComparer.Ordinal);
        var candidateWorkflows = new List<ExportWorkflow>();
        var candidateReusables = new List<ExportReusable>();
        foreach (var item in selection.Selected)
        {
            var definition = item.Definition;
            var sourceVersionId = definition.Id;
            planItems.TryGetValue(sourceVersionId, out var planItem);
            var findings = new List<CollectedFinding>();

            if (noPublished.Contains(sourceVersionId))
                findings.Add(VersionSelection.NoPublishedVersionFinding());

            var diagnostics = (planItem?.Diagnostics ?? [])
                .Concat(versionDiagnostics.Where(diagnostic => NamesVersion(diagnostic, sourceVersionId)))
                .DistinctBy(diagnostic => (diagnostic.Code, diagnostic.Path, diagnostic.Message, diagnostic.Severity))
                .ToArray();
            findings.AddRange(diagnostics.Select(Finding));
            if (diagnostics.Any(diagnostic => diagnostic.Severity == Elsa3MigrationDiagnosticSeverity.Error && Stage(diagnostic.Code) == FindingStage.Conversion))
                conversionRefused.Add(sourceVersionId);

            var blockedBy = new List<string>();
            var publishFailure = workflows.TryGetValue(sourceVersionId, out var failed) ? failed.PublishFailure : null;
            // A workflow refused because a workflow it dispatches is not published is blocked by that one, or, when that
            // one is not in the run, refused for it (#6315). Any other such refusal says why by its own message.
            var unpublishedTarget = WorkflowExecutableTargetNotPublishedException.Find(publishFailure);
            var dispatchTarget = dispatchBlockers.GetValueOrDefault(sourceVersionId);
            var targetOutsideRun = unpublishedTarget is not null && !sourceOfWorkflowDefinition.ContainsKey(unpublishedTarget.TargetDefinitionId);
            if (dispatchTarget is not null)
            {
                blockedBy.Add(dispatchTarget);
                // Publication stops at the first target that is not published; every other one this workflow starts
                // blocks it just as much, and the report names them all.
                blockedBy.AddRange(MissingTargetDetector.LiteralTargets(definition)
                    .Select(literal => sourceOfWorkflowDefinition.GetValueOrDefault(literal.Target))
                    .OfType<string>()
                    .Where(target => target != sourceVersionId
                                     && workflows.GetValueOrDefault(target)?.Status is not (WorkflowPublicationStatus.Published or WorkflowPublicationStatus.AlreadyPublished)));
            }
            var failureFindings = publishFailure is null ? []
                : PublishFindings(publishFailure, dispatchTarget is not null || targetOutsideRun ? unpublishedTarget : null, dispatchTarget is not null, reusableSources).ToArray();
            reusables.TryGetValue(sourceVersionId, out var reusableState);
            var notPublished = planItem is { IsReusable: true } && reusableState is not null
                               && reusableState.Status is not (ReusableActivityPublicationStatus.Published or ReusableActivityPublicationStatus.AlreadyPublished);
            // A reusable whose publication a dependency blocked names that dependency (FR-017) and reports one finding that
            // points at it; publishing did not stop at it. Its own diagnostic's guidance speaks to the upload API.
            var blockingDependency = notPublished && reusableState!.BlockedBy is { } blockedActivityVersion
                ? sourceOfActivityVersion.GetValueOrDefault(blockedActivityVersion, blockedActivityVersion)
                : null;
            var reusablePublishFindings = !notPublished ? []
                : blockingDependency is not null ? [DependencyNotPublishedFinding()]
                : PublishFindings(reusableState!.Diagnostics ?? [],
                    graphDiagnostics?.Find(ReusableActivityImportIdentity.ActivityDraft(sourceVersionId, planItem!.ConverterRevision)) ?? [],
                    // Only steps the Elsa 3 source holds: the conversion adds steps of its own to a body (an output's
                    // start value), and the author did not write those.
                    SourceSteps(graphDiagnostics?.BodySteps(ReusableActivityImportIdentity.ActivityDraft(sourceVersionId, planItem!.ConverterRevision)) ?? [], definition))
                    // The Set Output refusal names the output, so the author knows which declared output to change.
                    .Select(finding => finding is { Code: GraphPublishDiagnosticRecorder.SetOutputBindingInvalid, NodeId: { } setOutput }
                                       && MissingTargetDetector.LiteralMember(definition, setOutput, "outputName") is { } output
                        ? finding with { Message = $"Set Output '{setOutput}' sets output '{output}' (the entry with that 'name' in the workflow's top-level 'outputs' list). {finding.Message}" }
                        : finding)
                    .ToArray();
            if (blockingDependency is not null)
                blockedBy.Add(blockingDependency);

            // The same version twice in one file: each input gets one of its duplicate-input skips, in order.
            var key = (sourceVersionId, item.File);
            var occurrence = occurrences.GetValueOrDefault(key);
            occurrences[key] = occurrence + 1;
            var itemSkips = skips[key].Where(skip => skip.Code != Elsa3ReconciliationDiagnosticCodes.DuplicateInput)
                .Concat(skips[key].Where(skip => skip.Code == Elsa3ReconciliationDiagnosticCodes.DuplicateInput).Skip(occurrence).Take(1));
            foreach (var skip in itemSkips)
            {
                if (skip.BlockedBy is not null)
                    blockedBy.Add(skip.BlockedBy);
                // A skip for an error the conversion reported is that error, already a finding of its own.
                if (diagnostics.Any(diagnostic => diagnostic.Code == skip.Code && diagnostic.Severity == Elsa3MigrationDiagnosticSeverity.Error))
                    continue;

                // A publication refused with error diagnostics of its own is reported by them; its skip would repeat them.
                var isWorkflowPublishSkip = skip.Code == Elsa3ReconciliationDiagnosticCodes.PublishFailed;
                var publishSkip = isWorkflowPublishSkip || notPublished;
                var ownPublishFindings = isWorkflowPublishSkip ? failureFindings : reusablePublishFindings;
                if (publishSkip && ownPublishFindings.Any(finding => finding.Severity == FindingSeverity.Error))
                    continue;

                // Otherwise the skip reports the publication, which stopped there unless a dependency blocked it. The skip
                // of a reusable the publisher blocked carries no dependency; its publication state names it.
                var dependency = skip.BlockedBy ?? blockingDependency;
                var skipFinding = SkipFinding(skip, diagnostics, dependency);
                if (publishSkip)
                    skipFinding = skipFinding with { Stage = FindingStage.Publish, PublishStoppedHere = dependency is null };
                findings.Add(skipFinding);
            }

            // A definition with errors of its own is left out for those, and nothing then tests the reusables it uses.
            // The report names each one of this run that is refused or not published as blocking it too, so that the
            // first run already shows it and not only the run after its own findings are fixed.
            foreach (var used in (planItem?.Dependencies ?? []).Select(dependency => dependency.TargetSourceVersionId).Distinct(StringComparer.Ordinal))
            {
                if (used == sourceVersionId || blockedBy.Contains(used) || !refusedOrNotPublished(used))
                    continue;
                blockedBy.Add(used);
                // A reusable that was imported and not published for a dependency says so by its own publish finding.
                if (!findings.Concat(reusablePublishFindings).Any(finding => finding.Code is Elsa3ReconciliationDiagnosticCodes.BlockedByDependency or ReusableActivityImportDiagnosticCodes.DependencyNotPublished))
                    findings.Add(new(Elsa3ReconciliationDiagnosticCodes.BlockedByDependency, FindingSeverity.Error, Stage(Elsa3ReconciliationDiagnosticCodes.BlockedByDependency), null, null,
                        $"The definition was left out of the import ({Elsa3ReconciliationDiagnosticCodes.BlockedByDependency}).", null));
            }

            var published = false;
            if (planItem is { IsReusable: true } && reusableState is not null)
            {
                published = !notPublished;
                if (published)
                {
                    candidateReusables.Add(new ExportReusable(sourceVersionId, reusableState.ActivityDefinitionVersionId));
                    findings.AddRange(ReusableDispatchTargetFindings(definition, workflows, sourceOfWorkflowDefinition));
                }
                else
                    findings.AddRange(reusablePublishFindings);
            }

            if (workflows.TryGetValue(sourceVersionId, out var workflow))
            {
                if (workflow.SupersededBySourceVersionId is not null)
                {
                    findings.Add(new(Elsa3MigrationToolingCodes.SupersededVersion, FindingSeverity.Info, FindingStage.Publish, null, null,
                        planItem?.IsReusable == true
                            ? "A newer version of this definition was selected instead; this version's workflow was imported but not published."
                            : "A newer version of this definition was selected instead; this version was imported but not published.", null));
                }
                else if (workflow.Status is WorkflowPublicationStatus.Published or WorkflowPublicationStatus.AlreadyPublished)
                {
                    candidateWorkflows.Add(new ExportWorkflow(sourceVersionId, workflow.Workflow.WorkflowDefinitionId, workflow.Workflow.WorkflowVersionId));
                    published = true;
                }
                else
                {
                    published = false;
                    findings.AddRange(failureFindings);
                }
            }

            if (refusedIds.Contains(sourceVersionId))
                findings.Add(new(Elsa3MigrationToolingCodes.RunRefused, FindingSeverity.Error, FindingStage.Import, null, null,
                    "The import was refused for the whole run; see the run findings.", null));

            // A finding that names a node and no path gets the node's path in the Elsa 3 source: an Elsa 4 refusal names
            // the node by its id only, and the author edits the export by path.
            if (findings.Any(finding => finding is { Path: null, NodeId: not null }))
            {
                var nodePaths = Elsa3NodePaths.Of(definition);
                for (var index = 0; index < findings.Count; index++)
                    if (findings[index] is { Path: null, NodeId: { } nodeId } located && nodePaths.TryGetValue(nodeId, out var nodePath))
                        findings[index] = located with { Path = nodePath };
            }

            definitions.Add(new CollectedDefinition(
                definition.DefinitionId,
                definition.Name,
                definition.Version,
                sourceVersionId,
                planItem?.IsReusable ?? false,
                published,
                ExportedTo: null,
                blockedBy.Distinct(StringComparer.Ordinal).ToArray(),
                findings));
        }

        var runFindings = refusals.SelectMany(RefusalFindings)
            .DistinctBy(finding => (finding.Code, finding.Path, finding.Message))
            .ToArray();
        return new CollectedRun(definitions, runFindings, conversionRefused, new ExportCandidates(candidateWorkflows, candidateReusables));
    }

    /// <summary>
    /// The definition of the run each refused workflow waited on: the source version id of the dispatch target it was
    /// refused for, when that target is another definition of the run that was not published. A workflow that dispatches
    /// itself, a dispatch cycle (none of whose members can publish first) and a target that did publish are not a
    /// dependency to wait on, so they are left out and reported by their own message (#6315).
    /// </summary>
    /// <summary>
    /// A published reusable that starts a workflow this run did not publish. Elsa 4 checks literal dispatch targets
    /// when publishing a workflow, including dispatches inside reusable activities.
    /// </summary>
    private static IEnumerable<CollectedFinding> ReusableDispatchTargetFindings(
        Elsa3WorkflowDefinition definition,
        IReadOnlyDictionary<string, Elsa3WorkflowPublication> workflows,
        IReadOnlyDictionary<string, string> sourceOfWorkflowDefinition)
    {
        foreach (var (nodeId, target) in MissingTargetDetector.LiteralTargets(definition))
        {
            if (!sourceOfWorkflowDefinition.TryGetValue(target, out var targetVersion)
                || workflows.GetValueOrDefault(targetVersion)?.Status is WorkflowPublicationStatus.Published or WorkflowPublicationStatus.AlreadyPublished)
                continue;

            yield return new(Elsa3MigrationToolingCodes.ReusableDispatchTargetNotPublished, FindingSeverity.Warning, FindingStage.Publish, null, nodeId,
                $"This reusable workflow was published, but the workflow it starts at this node (definition id '{target}', source version '{targetVersion}') was not published in this run. " +
                "That missing literal target can block publication of a workflow that uses this reusable activity. An earlier published version of the target may satisfy the check.",
                $"Fix the findings of the definition with source version id '{targetVersion}' in this report and run the migration again. " +
                "Check that the intended target version and the workflows that use this reusable activity are published before using the migrated output.");
        }
    }

    private static Dictionary<string, string> DispatchBlockers(
        IReadOnlyDictionary<string, Elsa3WorkflowPublication> workflows,
        IReadOnlyDictionary<string, string> sourceOfWorkflowDefinition)
    {
        var blockers = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (sourceVersionId, publication) in workflows)
        {
            if (WorkflowExecutableTargetNotPublishedException.Find(publication.PublishFailure) is not { } unpublished
                || sourceOfWorkflowDefinition.GetValueOrDefault(unpublished.TargetDefinitionId) is not { } target
                || target == sourceVersionId
                || workflows.GetValueOrDefault(target)?.Status is WorkflowPublicationStatus.Published or WorkflowPublicationStatus.AlreadyPublished)
                continue;
            blockers[sourceVersionId] = target;
        }

        var cyclic = blockers.Keys.Where(start =>
        {
            var visited = new HashSet<string>(StringComparer.Ordinal);
            for (var next = blockers[start]; visited.Add(next) && blockers.TryGetValue(next, out var after); next = after)
                if (after == start)
                    return true;
            return false;
        }).ToArray();
        foreach (var sourceVersionId in cyclic)
            blockers.Remove(sourceVersionId);
        return blockers;
    }

    /// <summary>
    /// A run-level refusal's findings: its own diagnostics when it carries them (their messages are the converter's, or are
    /// replaced by the code table's fixed text), otherwise <c>ELS3-MIGRATION-IMPORT-REFUSED</c> with its fixed text. The
    /// refusal's cause and exception message are never copied (FR-019).
    /// </summary>
    private static IEnumerable<CollectedFinding> RefusalFindings(Elsa3ImportRunRefusal refusal)
    {
        var errors = refusal.Diagnostics.Where(diagnostic => diagnostic.Severity == Elsa3MigrationDiagnosticSeverity.Error).ToArray();
        if (refusal.Code is null || errors.Length == 0)
            return [new(Elsa3MigrationToolingCodes.ImportRefused, FindingSeverity.Error, FindingStage.Import, null, null, string.Empty, null)];
        // Every run finding is an import-stage finding (data-model), whoever owns its code.
        return errors.Select(error => Finding(error) with { Stage = FindingStage.Import });
    }

    /// <summary>
    /// A skip as an Error finding (FR-016). Its message is the matching diagnostic's own, which the converter redacts, or
    /// a fixed sentence; the skip's cause is never copied, because it can carry an Elsa 4 message (FR-019). A skip code
    /// that is a publication status rather than a code becomes a real code.
    /// </summary>
    private static CollectedFinding SkipFinding(Elsa3SkippedItem skip, IReadOnlyList<Elsa3MigrationDiagnostic> diagnostics, string? dependency)
    {
        // A reusable publication with no error code is skipped under its status name ('Refused', 'NotPublishedDependency').
        var isStatusName = skip.Code.All(char.IsLetter);
        // A refusal without a code is an Elsa 4 publication failure, which the code table's fixed text reports.
        var code = !isStatusName
            ? skip.Code
            : dependency is not null ? ReusableActivityImportDiagnosticCodes.DependencyNotPublished : ReusableActivityImportPublishPhase.PublicationFailed;
        var matching = diagnostics.FirstOrDefault(diagnostic => diagnostic.Code == code);
        return new CollectedFinding(
            code,
            FindingSeverity.Error,
            Stage(code),
            matching?.Path,
            matching is null ? null : NodeId(matching),
            matching?.Message ?? $"The definition was left out of the import ({code}).",
            matching?.Guidance,
            matching is null ? null : ComponentName(matching));
    }

    /// <summary>A reusable not published because a reusable it uses was not; its <c>blockedBy</c> names that one.</summary>
    private static CollectedFinding DependencyNotPublishedFinding() =>
        new(ReusableActivityImportDiagnosticCodes.DependencyNotPublished, FindingSeverity.Error, FindingStage.Publish, null, null,
            "This reusable activity was not published because a reusable activity it uses was not published.",
            "Fix the findings of the reusable workflow that blockedBy names on this finding, and run the migration again; this one is published then.");

    /// <summary>
    /// A reusable's publication diagnostics, with their own Elsa 4 messages (FR-019, Q14): publish stops at the first
    /// error (FR-014).
    /// </summary>
    /// <param name="diagnostics">The publication's diagnostics, as publishing reports them.</param>
    /// <param name="graph">
    /// What the graph provider itself reported for the same draft, when the run kept it. Publishing reports a provider's
    /// diagnostic by its code and declared static text only; the provider's own says which step and why, so it replaces
    /// the diagnostics of the same code, with guidance that names the change in the Elsa 3 source.
    /// </param>
    /// <param name="bodySteps">
    /// The built-in steps of the converted body, when the run kept them. A refusal for a part the host lacks names no
    /// step; the ones that need the part are reported in its place, one finding each.
    /// </param>
    private static IEnumerable<CollectedFinding> PublishFindings(IReadOnlyList<ActivityDiagnostic> diagnostics, IReadOnlyList<RecordedGraphDiagnostic> graph,
        IReadOnlyList<RecordedBodyStep> bodySteps)
    {
        var stopped = false;
        var located = graph.Select(diagnostic => diagnostic.Code).ToHashSet(StringComparer.Ordinal);
        foreach (var diagnostic in graph.Where(diagnostic => diagnostics.Any(reported => reported.Code == diagnostic.Code)))
        {
            var severity = diagnostic.Severity switch
            {
                ActivityDiagnosticSeverity.Error => FindingSeverity.Error,
                ActivityDiagnosticSeverity.Warning => FindingSeverity.Warning,
                _ => FindingSeverity.Info
            };
            var stopsHere = severity == FindingSeverity.Error && !stopped;
            stopped |= stopsHere;
            yield return new(diagnostic.Code, severity, FindingStage.Publish, null, diagnostic.NodeId, GraphPublishDiagnosticRecorder.MessageFor(diagnostic.Code, diagnostic.Message),
                severity == FindingSeverity.Error ? GraphPublishDiagnosticRecorder.GuidanceFor(diagnostic.Code) : GraphPublishDiagnosticRecorder.WarningGuidanceFor(diagnostic.Code),
                PublishStoppedHere: stopsHere, Elsa4Message: true);
        }

        diagnostics = diagnostics.Where(diagnostic => !located.Contains(diagnostic.Code)).ToArray();
        foreach (var diagnostic in diagnostics)
        {
            var severity = diagnostic.Severity switch
            {
                ActivityDiagnosticSeverity.Error => FindingSeverity.Error,
                ActivityDiagnosticSeverity.Warning => FindingSeverity.Warning,
                _ => FindingSeverity.Info
            };
            var stopsHere = severity == FindingSeverity.Error && !stopped;
            stopped |= stopsHere;
            // The host lacks the part that runs a step: nothing in the Elsa 3 definition lifts it, and Elsa 4's own
            // remediation speaks to the operator of the host. The finding names the steps that need the part.
            if (RuntimeConsumerRefusal.Is(diagnostic.Code))
            {
                var needing = RuntimeConsumerRefusal.StepsNeeding(diagnostic, bodySteps).ToArray();
                if (needing.Length == 0)
                    yield return new(diagnostic.Code, severity, FindingStage.Publish, null, null, RuntimeConsumerRefusal.GeneralTextWith(diagnostic.Message),
                        RuntimeConsumerRefusal.Guidance, PublishStoppedHere: stopsHere, Elsa4Message: true);
                foreach (var (step, does) in needing)
                {
                    yield return new(diagnostic.Code, severity, FindingStage.Publish, null, step.NodeId, RuntimeConsumerRefusal.StepText(does, diagnostic.Message),
                        RuntimeConsumerRefusal.Guidance, PublishStoppedHere: stopsHere, Elsa4Message: true);
                    stopsHere = false;
                }
                continue;
            }
            // An Elsa 4 diagnostic keeps its message and its remediation, except where the import rewrote the remediation
            // for the upload API (a new idempotency key, one apply); the code table's guidance speaks to the CLI there.
            var elsa4 = IsElsa4Code(diagnostic.Code);
            var uploadRemediation = UploadRemediationCodes.Contains(diagnostic.Code);
            yield return new(diagnostic.Code, severity, FindingStage.Publish, diagnostic.Location?.JsonPointer, null, diagnostic.Message,
                uploadRemediation ? null : diagnostic.Remediation, PublishStoppedHere: stopsHere, Elsa4Message: elsa4);
        }
    }

    /// <summary>
    /// A workflow publication's failure: its diagnostics with their own Elsa 4 messages when it carries them, otherwise
    /// its code. A compilation refusal carries neither: an unpublished dispatch target is reported as that dependency,
    /// any other refusal by its own message (#6315, FR-019 and Q14). Nothing for any other failure, which its
    /// <c>ELS3-RECONCILE-PUBLISH-FAILED</c> skip reports.
    /// </summary>
    /// <param name="failure">The exception the publication stopped at.</param>
    /// <param name="unpublishedTarget">The unpublished target in <paramref name="failure"/>'s chain, when it is reported as
    /// a dependency; otherwise <c>null</c>, and the refusal is reported by its own message.</param>
    /// <param name="targetInRun">Whether that target is a definition of this run, which <c>blockedBy</c> then names.</param>
    /// <param name="reusableSources">The Elsa 3 reusable workflow each imported reusable activity definition id came from.</param>
    private static IEnumerable<CollectedFinding> PublishFindings(
        Exception failure,
        WorkflowExecutableTargetNotPublishedException? unpublishedTarget,
        bool targetInRun,
        IReadOnlyDictionary<string, ReusableSource> reusableSources)
    {
        if (unpublishedTarget is not null)
        {
            // Publishing stopped at the target, unless the target is not a definition of this run.
            yield return new(Elsa3MigrationToolingCodes.DispatchTargetNotPublished, FindingSeverity.Error, FindingStage.Publish, null,
                unpublishedTarget.ExecutableNodeId, string.Empty, null, PublishStoppedHere: !targetInRun);
            yield break;
        }

        switch (failure)
        {
            case ImportedWorkflowInvalidException invalid:
                foreach (var finding in ValidationFindings(invalid.Errors, reusableSources))
                    yield return finding;
                break;
            case WorkflowExecutableCompilationException compilation when DataSelectionRejection(compilation) is { Findings.Length: > 0 } rejection:
                // A summary refusal ("One or more activity data references are invalid.") over per-reference findings,
                // each of which says which reference and why.
                foreach (var finding in ValidationFindings(rejection.Findings, reusableSources))
                    yield return finding;
                if (rejection.Findings.All(IsWarning))
                    yield return new(Elsa3MigrationToolingCodes.CompileRefused, FindingSeverity.Error, FindingStage.Publish, null, null,
                        compilation.Message, CompileRefusalGuidance, PublishStoppedHere: true, Elsa4Message: true);
                break;
            case WorkflowExecutableCompilationException compilation:
                var (code, nodeId, text) = CompileRefusalText.Read(compilation.Message);
                yield return new(code ?? Elsa3MigrationToolingCodes.CompileRefused, FindingSeverity.Error, FindingStage.Publish, null, nodeId,
                    text, CompileRefusalGuidance, PublishStoppedHere: true, Elsa4Message: true);
                break;
            case ExpressionPublicationValidationException validation when validation.Diagnostics.Count > 0:
                var stopped = false;
                foreach (var diagnostic in validation.Diagnostics)
                {
                    var severity = diagnostic.Severity.Equals("Error", StringComparison.OrdinalIgnoreCase) ? FindingSeverity.Error
                        : diagnostic.Severity.Equals("Warning", StringComparison.OrdinalIgnoreCase) ? FindingSeverity.Warning
                        : FindingSeverity.Info;
                    var stopsHere = severity == FindingSeverity.Error && !stopped;
                    stopped |= stopsHere;
                    yield return new(diagnostic.Code, severity, FindingStage.Publish, diagnostic.AuthoredPath, null, diagnostic.Message, null,
                        PublishStoppedHere: stopsHere, Elsa4Message: true);
                }

                if (!stopped)
                    yield return PublishFailed(validation.Code);
                break;
            case ExpressionPublicationValidationException validation:
                yield return PublishFailed(validation.Code);
                break;
            // The host refused to serve the workflow: its message names the step and says why (Q14).
            case PublicationActivationException { Code: HostRefusal.Code } activation when !string.IsNullOrWhiteSpace(activation.Message):
                var (refusedNode, refusal) = HostRefusal.Read(activation.Message);
                yield return new(activation.Code, FindingSeverity.Error, FindingStage.Publish, null, refusedNode, refusal, HostRefusal.Guidance,
                    PublishStoppedHere: true, Elsa4Message: true);
                break;
            case PublicationActivationException activation:
                yield return PublishFailed(activation.Code);
                break;
            case PublicationPreflightConflictException conflict:
                yield return PublishFailed(conflict.Code);
                break;
        }
    }

    /// <summary>
    /// Elsa 4 codes whose remediation the import rewrites for the upload API: the schema refusals
    /// (<c>ReusableActivityImportRefusals.SchemaWriteRefused</c>) and an insufficient version bump
    /// (<c>ReusableActivityImportPublishPhase.ForImport</c>).
    /// </summary>
    private static readonly HashSet<string> UploadRemediationCodes = new(StringComparer.Ordinal)
    {
        Elsa.Primitives.Exceptions.SchemaWriteRefusedException.RefusalCode,
        Elsa.Primitives.Exceptions.SchemaDormancyRefusedException.RefusalCode,
        "activity.version.bump-insufficient"
    };

    /// <summary>
    /// Whether a reusable's publication diagnostic is Elsa 4's own: the import writes some itself (an unexpected failure,
    /// a blocked dependency), whose texts speak to the upload API, so the code table's fixed text reports those.
    /// A schema refusal (<c>schema-write-refused</c>, <c>schema-version-not-finalized</c>) is Elsa 4's.
    /// </summary>
    private static bool IsElsa4Code(string code) =>
        !ImportCodes.Contains(code) && code != ReusableActivityImportPublishPhase.PublicationFailed;

    /// <summary>The Elsa 3 reusable workflow an imported reusable activity came from.</summary>
    private sealed record ReusableSource(string DefinitionId, string? Name);

    /// <summary>
    /// An Elsa 4 message names a reusable activity by its Elsa 4 definition id, which the import derived; the author of
    /// the Elsa 3 source knows it as a reusable workflow, so the finding names that workflow in its place (#6477).
    /// </summary>
    private static string NameReusableSources(string message, IReadOnlyDictionary<string, ReusableSource> reusableSources)
    {
        foreach (var (activityDefinitionId, source) in reusableSources)
            message = message.Replace($"reusable activity '{activityDefinitionId}'", string.IsNullOrWhiteSpace(source.Name)
                ? $"reusable workflow '{source.DefinitionId}'"
                : $"reusable workflow '{source.Name}' (definition '{source.DefinitionId}')", StringComparison.Ordinal);
        return message;
    }

    /// <summary>The activity data selection refusal a compilation refusal wraps, when it wraps one.</summary>
    /// <summary>One finding for each validation error, in Elsa 4's words; publishing stopped at the first that is not a warning.</summary>
    private static IEnumerable<CollectedFinding> ValidationFindings(IReadOnlyList<ValidationError> errors, IReadOnlyDictionary<string, ReusableSource> reusableSources)
    {
        var stoppedAt = errors.FirstOrDefault(error => !IsWarning(error));
        foreach (var error in errors)
        {
            var node = error.Path.Split('/', 2)[0];
            var message = NameReusableSources(error.Message, reusableSources);
            yield return new(string.IsNullOrWhiteSpace(error.Type) ? Elsa3MigrationToolingCodes.CompileRefused : error.Type,
                IsWarning(error) ? FindingSeverity.Warning : FindingSeverity.Error, FindingStage.Publish, null,
                // '$activity' and 'root' name the workflow or activity as a whole, not a node of the definition.
                node.Length == 0 || node.StartsWith('$') || node == "root" ? null : node,
                string.IsNullOrWhiteSpace(error.Path) ? message : $"{message} (Elsa 4 path: {error.Path})",
                CompileRefusalGuidance, PublishStoppedHere: ReferenceEquals(error, stoppedAt), Elsa4Message: true);
        }
    }

    private static bool IsWarning(ValidationError error) =>
        error.Severity.Equals(ValidationSeverities.Warning, StringComparison.OrdinalIgnoreCase);

    private static ActivityDataSelectionRejectedException? DataSelectionRejection(Exception failure)
    {
        for (Exception? current = failure; current is not null; current = current.InnerException)
            if (current is ActivityDataSelectionRejectedException rejection)
                return rejection;
        return null;
    }

    /// <summary>The guidance of a compilation refusal reported by its own message.</summary>
    internal const string CompileRefusalGuidance =
        "Elsa 4 gave this message when it checked the converted workflow before publishing it. In Elsa 3, change the workflow at the activity or property the message names, and run the migration again. " +
        "When nothing in the Elsa 3 workflow explains the message, the converter produced the problem: report a converter gap with this definition and this finding.";

    /// <summary>An Elsa 4 publication code; the report gives it the code table's fixed text, never the Elsa 4 message.</summary>
    private static CollectedFinding PublishFailed(string code) =>
        new(code, FindingSeverity.Error, FindingStage.Publish, null, null, string.Empty, null, PublishStoppedHere: true);

    private static CollectedFinding Finding(Elsa3MigrationDiagnostic diagnostic) =>
        new(diagnostic.Code,
            diagnostic.Severity switch
            {
                Elsa3MigrationDiagnosticSeverity.Error => FindingSeverity.Error,
                Elsa3MigrationDiagnosticSeverity.Warning => FindingSeverity.Warning,
                _ => FindingSeverity.Info
            },
            Stage(diagnostic.Code),
            diagnostic.Path,
            NodeId(diagnostic),
            diagnostic.Message,
            diagnostic.Guidance,
            ComponentName(diagnostic));

    /// <summary>The import's own codes come from the import stage; every other diagnostic of a plan item from the converter.</summary>
    private static FindingStage Stage(string code) => ImportCodes.Contains(code) ? FindingStage.Import : FindingStage.Conversion;

    /// <summary>The codes the import, the reconciliation and this tooling own, read from their constant classes.</summary>
    private static readonly HashSet<string> ImportCodes = new[]
        {
            typeof(ReusableActivityImportDiagnosticCodes),
            typeof(Elsa3ReconciliationDiagnosticCodes),
            typeof(Elsa3MigrationToolingCodes)
        }
        .SelectMany(type => type.GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static))
        .Where(field => field is { IsLiteral: true } && field.FieldType == typeof(string))
        .Select(field => (string)field.GetRawConstantValue()!)
        .ToHashSet(StringComparer.Ordinal);

    private static IReadOnlyList<RecordedBodyStep> SourceSteps(IReadOnlyList<RecordedBodyStep> steps, Elsa3WorkflowDefinition definition)
    {
        if (steps.Count == 0)
            return steps;
        var nodePaths = Elsa3NodePaths.Of(definition);
        return steps.Where(step => nodePaths.ContainsKey(step.NodeId)).ToArray();
    }

    private static string? NodeId(Elsa3MigrationDiagnostic diagnostic) => diagnostic.Metadata.GetValueOrDefault("ActivityNodeId") ?? diagnostic.Metadata.GetValueOrDefault("nodeId");

    private static string? ComponentName(Elsa3MigrationDiagnostic diagnostic) =>
        diagnostic.Metadata.GetValueOrDefault(Elsa3MigrationDiagnosticMetadataKeys.ComponentName);

    private static bool NamesVersion(Elsa3MigrationDiagnostic diagnostic, string sourceVersionId) =>
        diagnostic.Metadata.GetValueOrDefault("SourceVersionId") == sourceVersionId
        || diagnostic.PathSegments.Any(segment => segment.Kind == Elsa3MigrationPathSegmentKind.SourceVersion && segment.Identity == sourceVersionId);

    private static MigrationRunResult Refused(MigrationRequest request, MigrationRefusal refusal) =>
        new(RefusedExitCode, request.OutputPath, refusal);
}

/// <summary>What <see cref="Elsa3MigrationRun.Collect"/> gathered from the import.</summary>
/// <param name="ConversionRefused">The source version ids the converter refused.</param>
internal sealed record CollectedRun(
    IReadOnlyList<CollectedDefinition> Definitions,
    IReadOnlyList<CollectedFinding> RunFindings,
    IReadOnlySet<string> ConversionRefused,
    ExportCandidates Candidates);
