using Elsa.Activities.Design.Core.Models;
using Elsa.Persistence.Core.Contracts;
using Elsa.Persistence.Core.Models;
using Elsa.Primitives.Exceptions;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa3.Activities.Design.Import.Contracts;
using Elsa3.Activities.Design.Import.Models;
using Elsa3.Activities.Design.Import.Reconciliation.Models;
using Elsa3.Activities.Design.Import.Services;
using Elsa3.Models;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Elsa3.Activities.Design.Import.Reconciliation.Services;

/// <summary>What one run imports, and the hooks its caller observes it through.</summary>
/// <param name="SourceId">Names the collection (<c>elsa3-reconcile:{SourceId}</c>) and the publish phase's operation key.</param>
/// <param name="Inputs">The Elsa 3 definitions read, in input order.</param>
internal sealed record Elsa3ImportRunRequest(string SourceId, IReadOnlyList<Elsa3InputItem> Inputs)
{
    /// <summary>See <see cref="ReusableActivityImportCollection.AlsoAsWorkflow"/>.</summary>
    public IReadOnlyList<string> AlsoAsWorkflow { get; init; } = [];

    /// <summary>
    /// Called inside the persistence scope with the skips so far, at each point the sequence may stop before it
    /// commits: after input selection, after the analysis, and after each apply round that left items out. An exception
    /// it throws ends the run in that scope, before anything more is committed.
    /// </summary>
    public Action<PersistenceScope, IReadOnlyList<Elsa3SkippedItem>>? OnSkips { get; init; }

    /// <summary>Called inside the persistence scope with its result, before the next scope runs.</summary>
    public Action<Elsa3ImportRunResult>? OnScopeCompleted { get; init; }

    /// <summary>
    /// Also converts each item the apply left out because a reusable it uses was refused, for its own diagnostics only
    /// (<see cref="Elsa3ImportRunResult.BlockedDiagnostics"/>), so one migration inventory lists every finding (#6242).
    /// </summary>
    public bool AnalyzeBlockedItems { get; init; }
}

/// <summary>Where a run-level refusal happened.</summary>
internal enum Elsa3ImportRunStage
{
    /// <summary>The analysis reported an error that names no plan item.</summary>
    Analysis,

    /// <summary>The apply refused the selection without naming one selected item.</summary>
    Apply
}

/// <summary>
/// A refusal the run cannot pin on one definition: a plan error that names no item, or an apply refusal over the whole
/// selection (a credential-literal refusal, an identity collision, a persistence failure, or a validation refusal that
/// names no selected item). The run returns it instead of throwing (spec 1237 FR-013).
/// </summary>
/// <param name="Code">The refusal's code: the plan error's code, the first error code of a validation refusal, or
/// <c>null</c> when the exception carries none.</param>
/// <param name="Cause">The refusal's text: the plan error's message and guidance, or the exception's message followed
/// by a validation refusal's error diagnostics.</param>
/// <param name="Diagnostics">The plan error, or a validation refusal's diagnostics; empty for other exceptions.</param>
/// <param name="UnappliedSourceVersionIds">The selected source version ids the refusal kept from being applied.</param>
/// <param name="Exception">The apply's exception; <c>null</c> for <see cref="Elsa3ImportRunStage.Analysis"/>.</param>
internal sealed record Elsa3ImportRunRefusal(
    Elsa3ImportRunStage Stage,
    string? Code,
    string Cause,
    IReadOnlyList<Elsa3MigrationDiagnostic> Diagnostics,
    IReadOnlyList<string> UnappliedSourceVersionIds,
    Exception? Exception);

/// <summary>
/// One imported workflow version the run could publish. Only the newest of a workflow definition is
/// published; an older one is imported, has no <see cref="Status"/>, and names the version it was superseded by.
/// </summary>
/// <param name="Status">The publication's outcome; <c>null</c> for a superseded version.</param>
/// <param name="SupersededBySourceVersionId">For a superseded version: the source version id published instead.</param>
/// <param name="PublishFailure">For a failed publication: the first error the publication stopped at (FR-014).</param>
internal sealed record Elsa3WorkflowPublication(
    ReusableActivityImportedWorkflowVersion Workflow,
    WorkflowPublicationStatus? Status,
    string? SupersededBySourceVersionId,
    Exception? PublishFailure);

/// <summary>What one run did in one persistence scope.</summary>
/// <param name="PlanItems">The analysis' items with their diagnostics; empty when nothing was analysed.</param>
/// <param name="Skipped">The items left out, in the order they were left out, with their cause and code.</param>
/// <param name="ReusablePublications">The publish phase's states of the applied reusable versions.</param>
/// <param name="WorkflowPublications">The applied workflow versions whose reusables were published.</param>
/// <param name="Warnings">The conversion warnings of the applied items.</param>
/// <param name="Refusal">A refusal the run could not pin on one definition; nothing more ran in this scope after it.</param>
/// <param name="ApplyDiagnostics">
/// The diagnostics of the apply refusals the run located on selected items and left those items out for: the
/// conversion's own diagnostics of each refused item, which its plan item does not carry (spec 1237 T018).
/// </param>
/// <param name="BlockedDiagnostics">
/// With <see cref="Elsa3ImportRunRequest.AnalyzeBlockedItems"/>: the conversion diagnostics of the items left out
/// before the apply converted them, because a reusable they use was refused (#6242); they stay left out.
/// </param>
internal sealed record Elsa3ImportRunResult(
    PersistenceScope Scope,
    IReadOnlyList<ReusableActivityImportItem> PlanItems,
    IReadOnlyList<Elsa3SkippedItem> Skipped,
    IReadOnlyList<ReusableActivityPublicationState> ReusablePublications,
    IReadOnlyList<Elsa3WorkflowPublication> WorkflowPublications,
    IReadOnlyList<Elsa3MigrationDiagnostic> Warnings,
    Elsa3ImportRunRefusal? Refusal,
    IReadOnlyList<Elsa3MigrationDiagnostic> ApplyDiagnostics,
    IReadOnlyList<Elsa3MigrationDiagnostic> BlockedDiagnostics)
{
    /// <summary>Imported reusable activity versions that have been published, by this run or earlier.</summary>
    public int ReusablesInPlace => ReusablePublications.Count(state =>
        state.Status is ReusableActivityPublicationStatus.Published or ReusableActivityPublicationStatus.AlreadyPublished);

    /// <summary>Workflow definitions whose newest imported version has been published, by this run or earlier.</summary>
    public int WorkflowsInPlace => WorkflowPublications.Count(publication =>
        publication.Status is WorkflowPublicationStatus.Published or WorkflowPublicationStatus.AlreadyPublished);

    /// <summary>Of those, the ones this run published.</summary>
    public int WorkflowsPublished => WorkflowPublications.Count(publication => publication.Status == WorkflowPublicationStatus.Published);
}

/// <summary>
/// The Elsa 3 import sequence the startup task and the migration tooling share (spec 235, spec 1237 research R-2): input
/// selection, then per persistence scope and under <see cref="Elsa3StartupPublishingGrant"/> the collection analysis,
/// the plan selection, the apply (again after leaving out refused items and their dependents) and the publication of
/// the newest imported version of each workflow.
/// </summary>
internal sealed class Elsa3ImportRun(Elsa3ImportSelection selection, IPersistenceScopeRunner scopeRunner)
{
    public async Task<IReadOnlyList<Elsa3ImportRunResult>> RunAsync(Elsa3ImportRunRequest request, CancellationToken cancellationToken)
    {
        var (inputs, inputSkips) = selection.SelectInput(request.Inputs);
        var startId = Guid.NewGuid().ToString("N");
        var results = new List<Elsa3ImportRunResult>();

        await scopeRunner.RunAsync(
            async (scope, operationScope, token) =>
            {
                var result = await ImportAsync(request, scope, operationScope.ServiceProvider, inputs, inputSkips, startId, token);
                results.Add(result);
                request.OnScopeCompleted?.Invoke(result);
            },
            cancellationToken);

        return results;
    }

    private async Task<Elsa3ImportRunResult> ImportAsync(
        Elsa3ImportRunRequest request,
        PersistenceScope scope,
        IServiceProvider services,
        IReadOnlyList<Elsa3InputItem> inputs,
        IReadOnlyList<Elsa3SkippedItem> inputSkips,
        string startId,
        CancellationToken cancellationToken)
    {
        var skipped = new List<Elsa3SkippedItem>(inputSkips);
        var applyDiagnostics = new List<Elsa3MigrationDiagnostic>();
        request.OnSkips?.Invoke(scope, skipped);
        if (inputs.Count == 0)
            return Result(scope, [], skipped, applyDiagnostics);

        services.GetRequiredService<Elsa3StartupPublishingGrant>().Grant(scope.Value);
        var importer = services.GetRequiredService<IReusableActivityCollectionImporter>();
        var inputsById = inputs.ToDictionary(input => input.Definition.Id, StringComparer.Ordinal);
        var collection = new ReusableActivityImportCollection(
            $"elsa3-reconcile:{request.SourceId}",
            inputs.Select(input => input.Definition).ToArray(),
            // An id whose versions the input selection skipped is reported by that skip.
            request.AlsoAsWorkflow.Where(id => inputs.Any(input => input.Definition.DefinitionId == id) || request.Inputs.All(input => input.Definition.DefinitionId != id)).ToArray());

        var plan = await importer.AnalyzeAsync(collection, cancellationToken);
        // The plan repeats its items' errors, which the selection skips per item; an error that names no item cannot be
        // attributed, so it refuses the run.
        var itemIds = plan.Items.Select(item => item.SourceVersionId).ToHashSet(StringComparer.Ordinal);
        if (plan.Diagnostics.FirstOrDefault(diagnostic =>
                diagnostic.IsError && !itemIds.Contains(diagnostic.Metadata.GetValueOrDefault("SourceVersionId") ?? string.Empty)) is { } planError)
            return Result(scope, plan.Items, skipped, applyDiagnostics, refusal: new(
                Elsa3ImportRunStage.Analysis,
                planError.Code,
                Elsa3ImportSelection.Cause(planError.Message, planError.Guidance),
                [planError],
                inputs.Select(input => input.Definition.Id).ToArray(),
                Exception: null));

        var (selected, analysisSkips) = selection.SelectPlan(plan, inputsById);
        skipped.AddRange(analysisSkips);
        request.OnSkips?.Invoke(scope, skipped);

        var (result, refusal) = await ApplyAsync(request, importer, plan, collection, selected, inputsById, skipped, applyDiagnostics, scope, startId, cancellationToken);
        // Every item left out so far for a dependency was left out before the apply converted it.
        var blockedDiagnostics = request.AnalyzeBlockedItems
            ? await AnalyzeBlockedAsync(services, collection, plan, skipped, scope, cancellationToken)
            : [];
        if (refusal is not null)
            return Result(scope, plan.Items, skipped, applyDiagnostics, refusal: refusal, blocked: blockedDiagnostics);
        if (result is null)
            return Result(scope, plan.Items, skipped, applyDiagnostics, blocked: blockedDiagnostics);

        // A reusable the publisher did not publish blocks every workflow that uses it.
        var refused = (result.Publications ?? [])
            .Where(state => state.Status is not (ReusableActivityPublicationStatus.Published or ReusableActivityPublicationStatus.AlreadyPublished))
            .ToDictionary(
                state => state.SourceVersionId,
                NotPublished,
                StringComparer.Ordinal);
        var (publishable, publishSkips) = selection.Exclude(plan, refused, inputsById, result.AppliedSourceVersionIds, missingTargetState: "not published");
        skipped.AddRange(publishSkips);

        var publishableIds = publishable.ToHashSet(StringComparer.Ordinal);
        var workflows = (result.Workflows ?? []).Where(workflow => publishableIds.Contains(workflow.SourceVersionId)).ToArray();
        // A regular version older than the definition's newest version, when that one is a reusable without a workflow, is
        // superseded by it: the definition is an activity now, so its older workflow must not become the live one (#6325).
        // The rule follows the plan, as the dispatch refusal does, whatever became of the reusable version.
        var publisher = services.GetRequiredService<ImportedWorkflowPublisher>();
        var supersededByReusable = SupersededByReusable(plan, workflows);
        var outcomes = new Dictionary<string, WorkflowPublicationOutcome>(await publisher.PublishWithOutcomesAsync(
            workflows.Where(workflow => !supersededByReusable.ContainsKey(workflow.SourceVersionId)), scope.Value, cancellationToken), StringComparer.Ordinal);
        // A start never takes back a slot: a superseded version the slot still serves stays published, and is reported as
        // such, with a warning to retire it if it should no longer run. Once retired, it is reported superseded.
        var logger = services.GetService<ILogger<Elsa3ImportRun>>();
        foreach (var kept in await KeptLiveAsync(publisher, NewestReusableWithoutWorkflow(plan, workflows), workflows, supersededByReusable, logger, cancellationToken))
        {
            supersededByReusable.Remove(kept.SourceVersionId);
            outcomes[kept.SourceVersionId] = new(WorkflowPublicationStatus.AlreadyPublished);
            logger?.LogWarning(
                "Elsa 3 workflow '{DefinitionId}' is usable as an activity in its newest version, but version {Version}, which its slot still serves, stays published: a start never takes back a slot. Retire that publication if it should no longer run.",
                kept.WorkflowDefinitionId, kept.Version);
        }
        // A workflow whose publication fails stays imported, and the next start tries again (FR-012); it is reported as
        // a skip, so strict mode fails on it (FR-015).
        foreach (var sourceVersionId in outcomes.Where(entry => entry.Value.Status == WorkflowPublicationStatus.Failed).Select(entry => entry.Key))
        {
            var item = plan.Items.First(candidate => candidate.SourceVersionId == sourceVersionId);
            skipped.Add(new(Elsa3ReconciliationDiagnosticCodes.PublishFailed, inputsById[sourceVersionId].FilePath,
                item.SourceDefinitionId, item.SourceVersion, "The imported workflow could not be published; the warning before this one says why.",
                SourceVersionId: sourceVersionId));
        }

        return Result(scope, plan.Items, skipped, applyDiagnostics, result.Publications ?? [], Publications(workflows, outcomes, supersededByReusable), result.Warnings ?? [],
            blocked: blockedDiagnostics);
    }

    /// <summary>The conversion diagnostics of the items <paramref name="skipped"/> leaves out for a dependency (#6242).</summary>
    private static async ValueTask<IReadOnlyList<Elsa3MigrationDiagnostic>> AnalyzeBlockedAsync(
        IServiceProvider services,
        ReusableActivityImportCollection collection,
        ReusableActivityImportPlan plan,
        IReadOnlyList<Elsa3SkippedItem> skipped,
        PersistenceScope scope,
        CancellationToken cancellationToken)
    {
        var blocked = skipped
            .Where(skip => skip.Code == Elsa3ReconciliationDiagnosticCodes.BlockedByDependency && skip.SourceVersionId is not null)
            .Select(skip => skip.SourceVersionId!)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        return blocked.Length == 0
            ? []
            : await services.GetRequiredService<IReusableActivityImportBlockedItemAnalyzer>()
                .AnalyzeBlockedAsync(collection, plan, blocked, scope.Value, cancellationToken);
    }

    /// <summary>
    /// Applies the selection; when the apply refuses items it can locate, leaves them and their dependents out and
    /// applies again (spec 235 research R-5). Each round removes at least one item, so it ends. A refusal it cannot
    /// locate is returned.
    /// </summary>
    private async Task<(ReusableActivityImportApplyResult? Result, Elsa3ImportRunRefusal? Refusal)> ApplyAsync(
        Elsa3ImportRunRequest request,
        IReusableActivityCollectionImporter importer,
        ReusableActivityImportPlan plan,
        ReusableActivityImportCollection collection,
        IReadOnlyList<string> selected,
        IReadOnlyDictionary<string, Elsa3InputItem> inputsById,
        List<Elsa3SkippedItem> skipped,
        List<Elsa3MigrationDiagnostic> applyDiagnostics,
        PersistenceScope scope,
        string startId,
        CancellationToken cancellationToken)
    {
        while (selected.Count > 0)
        {
            try
            {
                return (await importer.ApplyAsync(
                    new(plan.PlanId, collection, selected, TenantId: scope.Value, OperationKey: $"elsa3-reconcile:{request.SourceId}:{startId}"),
                    cancellationToken), null);
            }
            catch (ReusableActivityImportValidationException exception) when (Locate(exception, selected) is { Count: > 0 } located)
            {
                var (remaining, refusals) = selection.Exclude(plan, located, inputsById, selected);
                applyDiagnostics.AddRange(exception.Diagnostics);
                skipped.AddRange(refusals);
                request.OnSkips?.Invoke(scope, skipped);
                selected = remaining;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                // A credential-literal refusal, an identity collision thrown by the commit, or a refusal that names no
                // item: the import does not attribute it to one item (spec 235 research R-5).
                var validation = exception as ReusableActivityImportValidationException;
                var errors = validation?.Diagnostics.Where(diagnostic => diagnostic.IsError).ToArray() ?? [];
                var details = validation is null
                    ? string.Empty
                    : " " + string.Join(" ", errors.Select(diagnostic => $"{diagnostic.Code}: {Elsa3ImportSelection.Cause(diagnostic.Message, diagnostic.Guidance)}"));
                return (null, new(
                    Elsa3ImportRunStage.Apply,
                    errors.FirstOrDefault()?.Code,
                    $"{exception.Message}{details}",
                    validation?.Diagnostics ?? [],
                    selected,
                    exception));
            }
        }

        return (null, null);
    }

    /// <summary>
    /// Why a reusable was not published, for its skip: its status and what its first error says, which is where a schema
    /// refusal names its family and versions (#5972). A refusal a later start can get past (a schema refusal, an
    /// unexpected failure) says the next start tries again instead of its remediation, which speaks to an upload applied
    /// under a new idempotency key; any other refusal comes back on every start, so it keeps its remediation. A version
    /// blocked by a dependency names only that dependency, whose own skip says why.
    /// </summary>
    internal static (string Code, string Cause) NotPublished(ReusableActivityPublicationState state)
    {
        var status = $"The reusable activity was not published ({state.Status}{(state.BlockedBy is null ? "" : $", blocked by '{state.BlockedBy}'")})";
        var error = state.BlockedBy is null
            ? state.Diagnostics?.FirstOrDefault(diagnostic => diagnostic.Severity == ActivityDiagnosticSeverity.Error)
            : null;
        var cause = error?.Code switch
        {
            null => $"{status}.",
            SchemaWriteRefusedException.RefusalCode or SchemaDormancyRefusedException.RefusalCode => $"{status}: {error.Message} The next start tries again.",
            ReusableActivityImportPublishPhase.PublicationFailed => $"{status}: {error.Message} The error logged before this one has the cause; the next start tries again.",
            _ => $"{status}: {Elsa3ImportSelection.Cause(error.Message, error.Remediation)}"
        };
        return (state.ErrorCode ?? state.Status.ToString(), cause);
    }

    /// <summary>
    /// The selected item each error diagnostic names, by its <c>SourceVersionId</c> metadata or else its source-version
    /// path segment; empty when any error names no selected item, because then the refusal cannot be attributed.
    /// </summary>
    internal static Dictionary<string, (string Code, string Cause)> Locate(ReusableActivityImportValidationException exception, IReadOnlyList<string> selected)
    {
        var selectedIds = selected.ToHashSet(StringComparer.Ordinal);
        var located = new Dictionary<string, (string, string)>(StringComparer.Ordinal);
        foreach (var diagnostic in exception.Diagnostics.Where(diagnostic => diagnostic.IsError))
        {
            var sourceVersionId = diagnostic.Metadata.GetValueOrDefault("SourceVersionId")
                                  ?? diagnostic.PathSegments.FirstOrDefault(segment => segment.Kind == Elsa3MigrationPathSegmentKind.SourceVersion)?.Identity;
            if (sourceVersionId is null || !selectedIds.Contains(sourceVersionId))
                return [];
            located.TryAdd(sourceVersionId, (diagnostic.Code, Elsa3ImportSelection.Cause(diagnostic.Message, diagnostic.Guidance)));
        }

        return located;
    }

    /// <summary>
    /// The publisher's outcome per newest version, and for each older version of the same workflow definition the
    /// version published instead.
    /// </summary>
    private static IReadOnlyList<Elsa3WorkflowPublication> Publications(
        IReadOnlyList<ReusableActivityImportedWorkflowVersion> workflows,
        IReadOnlyDictionary<string, WorkflowPublicationOutcome> outcomes,
        IReadOnlyDictionary<string, string> supersededByReusable)
    {
        var newestByDefinition = workflows
            .Where(workflow => outcomes.ContainsKey(workflow.SourceVersionId))
            .ToDictionary(workflow => workflow.WorkflowDefinitionId, workflow => workflow.SourceVersionId, StringComparer.Ordinal);
        return workflows
            .Select(workflow => outcomes.TryGetValue(workflow.SourceVersionId, out var outcome)
                ? new Elsa3WorkflowPublication(workflow, outcome.Status, null, outcome.Failure)
                : new Elsa3WorkflowPublication(workflow, null,
                    supersededByReusable.GetValueOrDefault(workflow.SourceVersionId) ?? newestByDefinition[workflow.WorkflowDefinitionId], null))
            .ToArray();
    }

    /// <summary>
    /// Each imported workflow version of an Elsa 3 definition whose newest plan version is a reusable without a workflow in
    /// this import, with that version.
    /// </summary>
    private static Dictionary<string, string> SupersededByReusable(
        ReusableActivityImportPlan plan,
        IReadOnlyList<ReusableActivityImportedWorkflowVersion> workflows)
    {
        var itemsById = plan.Items.GroupBy(item => item.SourceVersionId, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
        var newestReusable = NewestReusableWithoutWorkflow(plan, workflows);
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var workflow in workflows)
        {
            if (itemsById.TryGetValue(workflow.SourceVersionId, out var item) &&
                newestReusable.TryGetValue(item.SourceDefinitionId, out var reusable) &&
                reusable.SourceVersion > item.SourceVersion)
                result[workflow.SourceVersionId] = reusable.SourceVersionId;
        }

        return result;
    }

    /// <summary>
    /// Each Elsa 3 definition whose newest plan version is a reusable without a workflow in this import, with that version:
    /// none was asked for, or the version was refused.
    /// </summary>
    private static Dictionary<string, ReusableActivityImportItem> NewestReusableWithoutWorkflow(
        ReusableActivityImportPlan plan, IReadOnlyCollection<ReusableActivityImportedWorkflowVersion> workflows) =>
        plan.Items
            .GroupBy(item => item.SourceDefinitionId, StringComparer.Ordinal)
            .Select(group => group.OrderByDescending(item => item.SourceVersion).ThenByDescending(item => item.SourceVersionId, StringComparer.Ordinal).First())
            .Where(item => item.IsReusable && workflows.All(workflow => workflow.SourceVersionId != item.SourceVersionId))
            .ToDictionary(item => item.SourceDefinitionId, StringComparer.Ordinal);

    /// <summary>
    /// Per definition whose newest plan version is a reusable without a workflow, the superseded version of this start its slot
    /// serves now, if any. When the slot serves a version this start did not import (an earlier converter revision, a
    /// version left out this start, or an operator's own), it warns here, since no version of this start stands for it.
    /// Only the slot the default publication policy names is read; a side-by-side or explicit slot is not checked.
    /// </summary>
    private static async Task<IReadOnlyList<ReusableActivityImportedWorkflowVersion>> KeptLiveAsync(
        ImportedWorkflowPublisher publisher,
        IReadOnlyDictionary<string, ReusableActivityImportItem> newestReusable,
        IReadOnlyList<ReusableActivityImportedWorkflowVersion> workflows,
        IReadOnlyDictionary<string, string> superseded,
        ILogger? logger,
        CancellationToken cancellationToken)
    {
        var kept = new List<ReusableActivityImportedWorkflowVersion>();
        foreach (var (definitionId, reusable) in newestReusable.OrderBy(entry => entry.Key, StringComparer.Ordinal))
        {
            var definition = workflows.Where(workflow => StringComparer.Ordinal.Equals(workflow.WorkflowDefinitionId, definitionId)).ToArray();
            string? served;
            try
            {
                // The version only resolves the slot's publication policy; the Elsa 4 workflow id is the Elsa 3 definition id.
                served = await publisher.ServedVersionIdAsync(definitionId, reusable.SourceVersionId, cancellationToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                // A transient read failure must not fail the start; the next start checks again.
                logger?.LogWarning(exception,
                    "Could not read what the slot of Elsa 3 workflow '{DefinitionId}' serves; this start reports its versions superseded and the next start checks again.",
                    definitionId);
                continue;
            }

            if (served is null)
                continue;
            var match = definition.FirstOrDefault(workflow => StringComparer.Ordinal.Equals(workflow.WorkflowVersionId, served));
            if (match is not null && !superseded.ContainsKey(match.SourceVersionId))
                continue; // A version this start published as the definition's live workflow.
            if (match is not null)
                kept.Add(match);
            else
                logger?.LogWarning(
                    "Elsa 3 workflow '{DefinitionId}' is usable as an activity in its newest version, but its slot still serves workflow version '{ServedVersionId}', which is not among the workflow versions this start imported or published: a start never takes back a slot. Retire that publication if it should no longer run.",
                    definitionId, served);
        }

        return kept;
    }

    private static Elsa3ImportRunResult Result(
        PersistenceScope scope,
        IReadOnlyList<ReusableActivityImportItem> planItems,
        IReadOnlyList<Elsa3SkippedItem> skipped,
        IReadOnlyList<Elsa3MigrationDiagnostic> applyDiagnostics,
        IReadOnlyList<ReusableActivityPublicationState>? reusables = null,
        IReadOnlyList<Elsa3WorkflowPublication>? workflows = null,
        IReadOnlyList<Elsa3MigrationDiagnostic>? warnings = null,
        Elsa3ImportRunRefusal? refusal = null,
        IReadOnlyList<Elsa3MigrationDiagnostic>? blocked = null) =>
        new(scope, planItems, skipped.ToArray(), reusables ?? [], workflows ?? [], warnings ?? [], refusal, applyDiagnostics.ToArray(), blocked ?? []);
}
