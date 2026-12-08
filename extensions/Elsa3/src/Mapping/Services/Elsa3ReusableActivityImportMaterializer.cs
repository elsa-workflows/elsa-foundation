using Elsa.Serialization.Core;
using Elsa.Expressions.Core.Contracts;
using System.Text.Json;
using Elsa.Activities.Design.Core.Contracts;
using Elsa.Activities.Design.Core.Models;
using Elsa.Activities.Design.Persistence.Core.Entities;
using Elsa.Expressions.Core.Models;
using Elsa.Workflows.Design.Core.Models;
using Elsa.Workflows.Design.Persistence.Core.Entities;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Services;
using Elsa3.Activities.Design.Import.Contracts;
using Elsa3.Activities.Design.Import.Models;
using Elsa3.Mapping.ActivityMap.Rewrites;
using Elsa3.Mapping.Conversion;
using Elsa3.Mapping.Mappings;
using Elsa3.Models;

namespace Elsa3.Mapping.Services;

/// <summary>
/// Turns a reviewed Elsa 3 collection plan into Elsa 4 Design documents. A reusable workflow becomes graph provider
/// source only: no workflow is built for it (running an activity directly is #6325).
/// Exact reusable references are rewritten to the deterministic activity-version identities from the plan.
/// </summary>
public sealed class Elsa3ReusableActivityImportMaterializer(
    IElsa3DefinitionConverter converter,
    Elsa3ArgumentDefinitionToInputOutput argumentMapper,
    IActivityDefinitionLookup activityLookup) : IReusableActivityImportMaterializer, IReusableActivityImportBlockedItemAnalyzer
{
    private readonly IWellKnownTypeRegistry? _types;
    private readonly IVariableTypeDescriptorCatalog? _typeDescriptors;
    public Elsa3ReusableActivityImportMaterializer(IElsa3DefinitionConverter converter,
        Elsa3ArgumentDefinitionToInputOutput argumentMapper, IActivityDefinitionLookup activityLookup,
        IWellKnownTypeRegistry types, IVariableTypeDescriptorCatalog typeDescriptors)
        : this(converter, argumentMapper, activityLookup)
    {
        _types = types;
        _typeDescriptors = typeDescriptors;
    }

    private readonly IWorkflowExecutableSourceReferenceStore? _sourceReferences;
    private readonly IWorkflowExecutableStore? _executables;
    private readonly TimeProvider? _timeProvider;

    /// <summary>
    /// With the published executables, a bulk dispatch may also target a workflow already published in Elsa 4: its
    /// declared inputs come from the executable a dispatch pins (spec 1242 FR-016, Q2).
    /// </summary>
    public Elsa3ReusableActivityImportMaterializer(IElsa3DefinitionConverter converter,
        Elsa3ArgumentDefinitionToInputOutput argumentMapper, IActivityDefinitionLookup activityLookup,
        IWellKnownTypeRegistry types, IVariableTypeDescriptorCatalog typeDescriptors,
        IWorkflowExecutableSourceReferenceStore sourceReferences, IWorkflowExecutableStore executables, TimeProvider timeProvider)
        : this(converter, argumentMapper, activityLookup, types, typeDescriptors)
    {
        _sourceReferences = sourceReferences;
        _executables = executables;
        _timeProvider = timeProvider;
    }

    private ValueTask<IReadOnlyDictionary<string, IReadOnlyList<string>>> BulkDispatchTargetInputsAsync(
        IEnumerable<Elsa3WorkflowDefinition> sources,
        IReadOnlyDictionary<string, IReadOnlyList<string>> sameImport,
        IReadOnlyDictionary<string, IReadOnlyList<string>> leftOut,
        string? tenantId,
        CancellationToken cancellationToken)
    {
        if (_sourceReferences is null || _executables is null || _timeProvider is null)
            return BulkDispatchTargetInputsAsync(sources, sameImport, published: null, cancellationToken, leftOut);

        IReadOnlyCollection<Elsa.Workflows.Runtime.Core.Models.WorkflowExecutableSourceReference>? published = null;
        return BulkDispatchTargetInputsAsync(sources, sameImport, async (target, token) =>
        {
            // The live published reference a dispatch would pin for the import's tenant, as DispatchPinSource picks it.
            published ??= await _sourceReferences.ListAllAsync(
                Elsa.Workflows.Runtime.Core.Models.WorkflowExecutableReferenceScope.Published,
                liveOnly: true,
                now: _timeProvider.GetUtcNow(),
                token);
            var reference = SelectPublishedTarget(published, tenantId, target);
            return reference is not null && await _executables.FindAsync(reference.ArtifactId, token) is { InputContract: { } contract }
                ? contract.Inputs.Select(input => input.Name).ToArray()
                : null;
        }, cancellationToken, leftOut);
    }

    /// <summary>The declared input names of the newest version of each workflow a dispatch can start, by definition id.</summary>
    private static Dictionary<string, IReadOnlyList<string>> DeclaredInputs(IEnumerable<Elsa3WorkflowDefinition> sources) =>
        DispatchTargets(sources)
            .GroupBy(x => x.DefinitionId, StringComparer.Ordinal)
            .ToDictionary(
                x => x.Key,
                x => (IReadOnlyList<string>)(x.OrderByDescending(y => y.Version).ThenByDescending(y => y.Id, StringComparer.Ordinal).First()
                    .Inputs ?? []).Select(input => input.Name).ToArray(),
                StringComparer.Ordinal);

    /// <summary>
    /// The live published reference of <paramref name="definitionId"/> a dispatch in <paramref name="tenantId"/> would
    /// pin, among the publications DispatchPinSource counts (spec 1255 FR-004): those of that tenant and those without a
    /// tenant, newest first. When they name more than one executable, publication refuses the dispatch as ambiguous;
    /// the newest is still read here, so the conversion does not report a published target as unknown. Another
    /// tenant's workflow of the same id is never read.
    /// </summary>
    internal static Elsa.Workflows.Runtime.Core.Models.WorkflowExecutableSourceReference? SelectPublishedTarget(
        IEnumerable<Elsa.Workflows.Runtime.Core.Models.WorkflowExecutableSourceReference> published,
        string? tenantId,
        string definitionId) =>
        published
            .Where(candidate => (candidate.TenantId is null || StringComparer.Ordinal.Equals(candidate.TenantId, tenantId)) &&
                                StringComparer.Ordinal.Equals(candidate.DefinitionId, definitionId))
            .OrderByDescending(candidate => candidate.PublishedAt)
            .ThenBy(candidate => candidate.SourceReferenceId, StringComparer.Ordinal)
            .FirstOrDefault();

    /// <summary>
    /// The declared inputs of every workflow a selected definition's BulkDispatchWorkflows starts by literal id (spec 1242
    /// FR-016): the newest selected version in this import, else what <paramref name="published"/> reads from the live
    /// published Elsa 4 workflow, else a definition of the collection this apply left out (<paramref name="leftOut"/>: a
    /// target refused for a finding of its own still declares its inputs, and the bulk dispatch is then refused at
    /// publication for the unpublished target, as a Dispatch Workflow is). A target found in none is left out, and the
    /// conversion refuses the bulk dispatch. The Elsa 4 definition id is the Elsa 3 definition id unchanged.
    /// </summary>
    internal static async ValueTask<IReadOnlyDictionary<string, IReadOnlyList<string>>> BulkDispatchTargetInputsAsync(
        IEnumerable<Elsa3WorkflowDefinition> sources,
        IReadOnlyDictionary<string, IReadOnlyList<string>> sameImport,
        Func<string, CancellationToken, ValueTask<IReadOnlyList<string>?>>? published,
        CancellationToken cancellationToken,
        IReadOnlyDictionary<string, IReadOnlyList<string>>? leftOut = null)
    {
        var targets = sources
            .SelectMany(source => source.Root is null ? [] : BulkDispatchTargets(JsonSerializer.SerializeToElement(source.Root, JsonOptions)))
            .ToHashSet(StringComparer.Ordinal);
        var result = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        foreach (var target in targets.Order(StringComparer.Ordinal))
        {
            if (sameImport.TryGetValue(target, out var declared))
                result[target] = declared;
            else if (published is not null && await published(target, cancellationToken) is { } publishedInputs)
                result[target] = publishedInputs;
            else if (leftOut is not null && leftOut.TryGetValue(target, out var leftOutInputs))
                result[target] = leftOutInputs;
        }

        return result;
    }

    /// <summary>The literal <c>workflowDefinitionId</c> of every BulkDispatchWorkflows node in an Elsa 3 activity tree.</summary>
    private static IEnumerable<string> BulkDispatchTargets(JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                if (element.TryGetProperty("type", out var type) && type.ValueKind == JsonValueKind.String &&
                    StringComparer.Ordinal.Equals(type.GetString(), "Elsa.BulkDispatchWorkflows"))
                {
                    foreach (var property in element.EnumerateObject())
                    {
                        if (StringComparer.OrdinalIgnoreCase.Equals(property.Name, "workflowDefinitionId") &&
                            Elsa3TypedValues.TryGetLiteral(property.Value, out var literal) && !string.IsNullOrWhiteSpace(literal))
                            yield return literal.Trim();
                    }
                }

                foreach (var property in element.EnumerateObject())
                foreach (var target in BulkDispatchTargets(property.Value))
                    yield return target;
                break;
            case JsonValueKind.Array:
                foreach (var item in element.EnumerateArray())
                foreach (var target in BulkDispatchTargets(item))
                    yield return target;
                break;
        }
    }

    /// <summary>The versions a dispatch can start: every version that is not usable as an activity.</summary>
    private static IEnumerable<Elsa3WorkflowDefinition> DispatchTargets(IEnumerable<Elsa3WorkflowDefinition> sources) =>
        sources.Where(source => source.Options?.UsableAsActivity != true);

    /// <summary>The category of an imported activity whose Elsa 3 workflow names none.</summary>
    internal const string DefaultCategory = "Elsa 3 reusable workflows";

    /// <summary>
    /// The imported activity's category (#6068): the <c>activityCategory</c> of the definition's oldest reusable version,
    /// or <see cref="DefaultCategory"/> when it sets none. A version that is not reusable had no activity in Elsa 3. The
    /// category is part of the activity definition's identity, like its display name, so it comes from a version a later
    /// export still holds: a newer version's category would change it, and the next import would collide with the
    /// stored definition.
    /// </summary>
    private static string ActivityCategory(IEnumerable<Elsa3WorkflowDefinition> versions)
    {
        var oldest = versions
            .Where(version => version.Options?.UsableAsActivity == true)
            .OrderBy(version => version.Version)
            .ThenBy(version => version.Id, StringComparer.Ordinal)
            .FirstOrDefault();
        return string.IsNullOrWhiteSpace(oldest?.Options?.ActivityCategory) ? DefaultCategory : oldest.Options.ActivityCategory;
    }

    /// <summary>The info of a reusable version whose own category is not the one the imported activity keeps (#6068).</summary>
    private static Elsa3MigrationDiagnostic? CategoryNotice(ReusableActivityImportItem item, Elsa3WorkflowDefinition source, string category)
    {
        var own = string.IsNullOrWhiteSpace(source.Options?.ActivityCategory) ? DefaultCategory : source.Options.ActivityCategory;
        return StringComparer.Ordinal.Equals(own, category) ? null : new Elsa3MigrationDiagnostic(
            Elsa3MigrationDiagnosticSeverity.Info,
            ReusableActivityImportDiagnosticCodes.CategoryFromOldestVersion,
            "This version names another activity category than the definition's oldest reusable version, and Elsa 4 keeps one category per activity.",
            "$.options.activityCategory",
            "Elsa 4 lists the imported activity under the category of the definition's oldest reusable version, so a later export imports onto the same activity. Elsa 3 listed it under the published version's category.",
            DiagnosticMetadata(item));
    }

    private const string SequenceTypeKey = "Elsa.Activities.Sequence.Activities.Sequence";
    private const string SequenceStructureKind = "elsa.sequence.structure";
    /// <summary>Structure kinds that complete only with Done or Break, so a wrapping Sequence's Done is theirs.</summary>
    private static readonly HashSet<string> DoneCompletingStructureKinds = new(StringComparer.Ordinal)
    {
        "elsa.flowchart.structure", SequenceStructureKind, "elsa.parallel.structure", "elsa.foreach.structure",
        "elsa.for.structure", "elsa.while.structure", "elsa.do.structure"
    };
    private const string StructureSchemaVersion = "1.0.0";

    private static readonly JsonSerializerOptions JsonOptions = new(Elsa.Serialization.Core.JsonBaseline.Options);

    public async ValueTask<ReusableActivityImportMutation> MaterializeAsync(
        ReusableActivityImportCollection collection,
        ReusableActivityImportPlan plan,
        IReadOnlyList<ReusableActivityImportItem> selection,
        string? tenantId = null,
        CancellationToken cancellationToken = default)
    {
        var selectedById = selection.ToDictionary(x => x.SourceVersionId, StringComparer.Ordinal);
        var sourceById = collection.Definitions
            .Where(x => selectedById.ContainsKey(x.Id))
            .ToDictionary(x => x.Id, StringComparer.Ordinal);
        var selectedDefinitionIds = sourceById.Values
            .Select(x => x.DefinitionId)
            .ToHashSet(StringComparer.Ordinal);
        var canonicalByDefinition = collection.Definitions
            .Where(x => selectedDefinitionIds.Contains(x.DefinitionId))
            .GroupBy(x => x.DefinitionId, StringComparer.Ordinal)
            .ToDictionary(
                x => x.Key,
                x => x.OrderBy(y => y.Version).ThenBy(y => y.Id, StringComparer.Ordinal).First(),
                StringComparer.Ordinal);
        var categoryByDefinition = collection.Definitions
            .Where(x => selectedDefinitionIds.Contains(x.DefinitionId))
            .GroupBy(x => x.DefinitionId, StringComparer.Ordinal)
            .ToDictionary(x => x.Key, ActivityCategory, StringComparer.Ordinal);
        var activities = new List<ImportedReusableActivity>();
        var workflows = new List<ImportedWorkflow>();
        var failures = new List<Elsa3MigrationDiagnostic>();
        var warnings = new List<Elsa3MigrationDiagnostic>();

        // Reusable versions convert in publish order, so each caller reads the outcomes of the target it routes on
        // from that target's own conversion (spec 246 R-9); non-reusable workflows follow.
        var reusable = Elsa3ReusableImportOrder.Order(selection.Where(x => x.IsReusable).ToArray(), out var unordered);
        if (unordered.Count > 0)
            throw new ReusableActivityImportValidationException(
                "The selected reusable Elsa 3 versions cannot be published in any order.",
                unordered.Select(id => new Elsa3MigrationDiagnostic(
                    Elsa3MigrationDiagnosticSeverity.Error,
                    ReusableActivityImportDiagnosticCodes.DependencyCycle,
                    $"Reusable source version '{id}' cannot be published: it waits, directly or through the versions it uses, on a version that in turn waits on it, because Elsa 4 publishes each workflow's versions oldest first.",
                    guidance: "Typically an older version of one workflow uses a newer version of another, and an older version of that one uses a newer version of the first. Separate imports do not help. Select fewer versions, for example only the newest version of each workflow.",
                    metadata: new Dictionary<string, string>(StringComparer.Ordinal) { ["SourceVersionId"] = id },
                    pathSegments: [new(Elsa3MigrationPathSegmentKind.SourceVersion, id)])).ToArray());
        var convertedById = new Dictionary<string, Elsa3ConvertedDefinition>(StringComparer.Ordinal);

        // A dispatch pins the target's newest published version, and this import publishes the newest selected version of
        // each workflow, so that is the one a literal input map must fit (#5808). A reusable has no workflow to dispatch
        // (#6325), so its versions are never a target.
        var dispatchTargetInputs = DeclaredInputs(sourceById.Values);

        var bulkDispatchTargetInputs = await BulkDispatchTargetInputsAsync(
            sourceById.Values, dispatchTargetInputs, DeclaredInputs(collection.Definitions), tenantId, cancellationToken);

        foreach (var item in reusable.Concat(selection.Where(x => !x.IsReusable).OrderBy(x => x.SourceVersionId, StringComparer.Ordinal)))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var source = sourceById[item.SourceVersionId];
            // A target that did not convert already fails the apply with its own diagnostics.
            if (item.Rewrites.Any(rewrite => !convertedById.ContainsKey(rewrite.TargetSourceVersionId)))
                continue;
            var replacements = BuildReplacements(item, sourceById, selectedById, convertedById);
            var conversion = await converter.ConvertAsync(
                new Elsa3ConversionRequest(source, item.IsReusable, replacements, DiagnosticMetadata(item), dispatchTargetInputs, bulkDispatchTargetInputs),
                cancellationToken);
            if (!conversion.Succeeded)
            {
                failures.AddRange(conversion.Diagnostics);
                continue;
            }

            warnings.AddRange(conversion.Diagnostics.Where(diagnostic => !diagnostic.IsError));
            var converted = conversion.Value!;
            if (item.IsReusable)
            {
                convertedById[item.SourceVersionId] = converted;
                var lineage = canonicalByDefinition[source.DefinitionId];
                var category = categoryByDefinition[source.DefinitionId];
                if (CategoryNotice(item, source, category) is { } notice)
                    warnings.Add(notice);
                activities.Add(BuildActivity(item, source, lineage, category, await WithInitialOutputsAsync(item, converted, cancellationToken)));
            }
            else
            {
                workflows.Add(BuildWorkflow(item, source, canonicalByDefinition[source.DefinitionId], converted.State));
            }
        }

        // FR-018: one unconvertible item refuses the whole apply, reporting every item's diagnostics.
        if (failures.Count > 0)
            throw new ReusableActivityImportValidationException(
                "One or more selected Elsa 3 definitions could not be converted.",
                failures);

        return new(
            plan.PlanId,
            plan.CollectionId,
            selection.Select(x => x.SourceVersionId).Order(StringComparer.Ordinal).ToArray(),
            activities,
            workflows.OrderBy(x => x.Version.Id, StringComparer.Ordinal).ToArray(),
            Warnings: warnings);
    }

    /// <inheritdoc />
    /// <remarks>
    /// The blocked items and every reusable they use, directly or through others, convert in publish order, so each
    /// reference reads the contract of its target's own conversion where it has one. Only the blocked items' diagnostics
    /// are returned: the others report their own through the apply. Dispatch inputs are read as for an import of every
    /// plan item, the selection the run started from.
    /// </remarks>
    public async ValueTask<IReadOnlyList<Elsa3MigrationDiagnostic>> AnalyzeBlockedAsync(
        ReusableActivityImportCollection collection,
        ReusableActivityImportPlan plan,
        IReadOnlyCollection<string> blockedSourceVersionIds,
        string? tenantId = null,
        CancellationToken cancellationToken = default)
    {
        var itemsById = plan.Items.ToDictionary(x => x.SourceVersionId, StringComparer.Ordinal);
        var sourceById = collection.Definitions
            .Where(x => itemsById.ContainsKey(x.Id))
            .GroupBy(x => x.Id, StringComparer.Ordinal)
            .ToDictionary(x => x.Key, x => x.First(), StringComparer.Ordinal);
        var blocked = blockedSourceVersionIds.Where(sourceById.ContainsKey).ToHashSet(StringComparer.Ordinal);
        if (blocked.Count == 0)
            return [];

        // The blocked items and the reusables they reach.
        var reached = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Stack<string>(blocked);
        while (pending.TryPop(out var id))
        {
            if (!sourceById.ContainsKey(id) || !reached.Add(id))
                continue;
            foreach (var rewrite in itemsById[id].Rewrites)
                pending.Push(rewrite.TargetSourceVersionId);
        }

        var involved = reached.Select(id => itemsById[id]).ToArray();
        var reusable = Elsa3ReusableImportOrder.Order(involved.Where(x => x.IsReusable).ToArray(), out var unordered);
        var unorderedIds = unordered.ToHashSet(StringComparer.Ordinal);
        var order = reusable
            .Concat(involved.Where(x => unorderedIds.Contains(x.SourceVersionId)).OrderBy(x => x.SourceVersionId, StringComparer.Ordinal))
            .Concat(involved.Where(x => !x.IsReusable).OrderBy(x => x.SourceVersionId, StringComparer.Ordinal));

        var dispatchTargetInputs = DeclaredInputs(sourceById.Values);
        var bulkDispatchTargetInputs = await BulkDispatchTargetInputsAsync(
            involved.Select(x => sourceById[x.SourceVersionId]), dispatchTargetInputs, DeclaredInputs(collection.Definitions), tenantId, cancellationToken);

        var convertedById = new Dictionary<string, Elsa3ConvertedDefinition>(StringComparer.Ordinal);
        var diagnostics = new List<Elsa3MigrationDiagnostic>();
        foreach (var item in order)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (replacements, declaredOnly) = AnalysisReplacements(item, sourceById, convertedById);
            var conversion = await converter.ConvertAsync(
                new Elsa3ConversionRequest(sourceById[item.SourceVersionId], item.IsReusable, replacements, DiagnosticMetadata(item), dispatchTargetInputs, bulkDispatchTargetInputs),
                cancellationToken);
            if (conversion.Succeeded && item.IsReusable)
                convertedById[item.SourceVersionId] = conversion.Value!;
            if (blocked.Contains(item.SourceVersionId))
                diagnostics.AddRange(conversion.Diagnostics.Where(diagnostic => !RoutesOnDeclaredOnly(diagnostic, declaredOnly)));
        }

        return diagnostics;
    }

    /// <summary>
    /// A blocked item's replacements: each target's converted contract where it converted, else what its Elsa 3
    /// definition declares, with <c>Done</c> and its declared outcomes; also returns the node ids of the latter.
    /// </summary>
    private (IReadOnlyDictionary<string, Elsa3ActivityExactReplacement> Replacements, IReadOnlySet<string> DeclaredOnly) AnalysisReplacements(
        ReusableActivityImportItem owner,
        IReadOnlyDictionary<string, Elsa3WorkflowDefinition> sourceById,
        IReadOnlyDictionary<string, Elsa3ConvertedDefinition> convertedById)
    {
        var replacements = new Dictionary<string, Elsa3ActivityExactReplacement>(StringComparer.Ordinal);
        var declaredOnly = new HashSet<string>(StringComparer.Ordinal);
        foreach (var rewrite in owner.Rewrites)
        {
            if (!sourceById.TryGetValue(rewrite.TargetSourceVersionId, out var targetSource))
                continue;
            IReadOnlySet<string> outcomes;
            if (convertedById.TryGetValue(rewrite.TargetSourceVersionId, out var converted))
            {
                outcomes = CompletionOutcomes(converted);
            }
            else
            {
                outcomes = (targetSource.Outcomes ?? []).Append("Done").ToHashSet(StringComparer.Ordinal);
                declaredOnly.Add(rewrite.NodeId);
            }

            replacements.TryAdd(rewrite.NodeId, new(
                rewrite.TargetActivityDefinitionVersionId,
                (targetSource.Inputs ?? []).Select(DeclaredInput).ToArray(),
                (targetSource.Outputs ?? []).Select(x => x.Name).ToHashSet(StringComparer.OrdinalIgnoreCase),
                outcomes));
        }

        return (replacements, declaredOnly);
    }

    /// <summary>
    /// A declared input of a reusable the analysis reads: as the import maps it, or typed <c>Any</c> when its type does
    /// not map, which may be why that reusable was refused; the analysis must not fail on it.
    /// </summary>
    private InputDefinition DeclaredInput(Elsa3WorkflowArgumentDefinition input)
    {
        try
        {
            return argumentMapper.MapInput(input);
        }
        catch (ArgumentException)
        {
            return new(input.Name, input.Name, new Elsa.Primitives.Models.TypeReference(Elsa.Primitives.Models.TypeAliasConvention.AnyAlias),
                StorageDriverType: null, $"{input.DisplayName}", input.Category, IsNullable: true, Description: input.Description, UiHint: input.UiHint);
        }
    }

    /// <summary>
    /// A connection that leaves a reference read against its target's declarations, on an outcome they lack: only the
    /// target's converted contract can tell, since a reusable completes with every outcome its Complete nodes name.
    /// </summary>
    private static bool RoutesOnDeclaredOnly(Elsa3MigrationDiagnostic diagnostic, IReadOnlySet<string> declaredOnly) =>
        StringComparer.Ordinal.Equals(diagnostic.Code, Elsa3ActivityDiagnosticCodes.GraphOutcomeUnmapped)
        && diagnostic.Metadata.GetValueOrDefault("ActivityNodeId") is { } nodeId
        && declaredOnly.Contains(nodeId);

    private static IReadOnlyDictionary<string, string> DiagnosticMetadata(ReusableActivityImportItem item) =>
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["SourceDefinitionId"] = item.SourceDefinitionId,
            ["SourceVersionId"] = item.SourceVersionId
        };

    private IReadOnlyDictionary<string, Elsa3ActivityExactReplacement> BuildReplacements(
        ReusableActivityImportItem owner,
        IReadOnlyDictionary<string, Elsa3WorkflowDefinition> sourceById,
        IReadOnlyDictionary<string, ReusableActivityImportItem> selectedById,
        IReadOnlyDictionary<string, Elsa3ConvertedDefinition> convertedById)
    {
        var replacements = new Dictionary<string, Elsa3ActivityExactReplacement>(StringComparer.Ordinal);
        foreach (var rewrite in owner.Rewrites)
        {
            var targetSource = sourceById[rewrite.TargetSourceVersionId];
            var targetItem = selectedById[rewrite.TargetSourceVersionId];
            if (!targetItem.IsReusable || !StringComparer.Ordinal.Equals(targetItem.ActivityDefinitionVersionId, rewrite.TargetActivityDefinitionVersionId))
                throw new InvalidOperationException($"Import rewrite target '{rewrite.TargetSourceVersionId}' is not the selected reusable version declared by the plan.");
            if (!replacements.TryAdd(rewrite.NodeId, new(
                    rewrite.TargetActivityDefinitionVersionId,
                    targetSource.Inputs.Select(argumentMapper.MapInput).ToArray(),
                    targetSource.Outputs.Select(x => x.Name).ToHashSet(StringComparer.OrdinalIgnoreCase),
                    CompletionOutcomes(convertedById[rewrite.TargetSourceVersionId]))))
                throw new InvalidOperationException($"Import plan contains multiple rewrites for node '{rewrite.NodeId}' in source '{owner.SourceVersionId}'.");
        }
        return replacements;
    }

    /// <summary>
    /// The outcomes a caller's connections route by (spec 239 R-3): the names of the target's converted boundary
    /// outcomes, the list its published contract declares (spec 246 R-9), so the two cannot disagree.
    /// </summary>
    private static IReadOnlySet<string> CompletionOutcomes(Elsa3ConvertedDefinition target) =>
        target.BoundaryOutcomes.Select(outcome => outcome.Name).ToHashSet(StringComparer.Ordinal);

    private ImportedReusableActivity BuildActivity(
        ReusableActivityImportItem item,
        Elsa3WorkflowDefinition source,
        Elsa3WorkflowDefinition lineage,
        string category,
        Elsa3ConvertedDefinition converted)
    {
        var definitionId = item.ActivityDefinitionId!;
        var definition = new ActivityDefinition
        {
            Id = definitionId,
            ActivityTypeKey = item.ActivityTypeKey!,
            Category = category,
            DisplayName = lineage.Name,
            Description = lineage.Description,
            CreatedAt = lineage.CreatedAt,
            LastModifiedAt = lineage.CreatedAt
        };
        var version = new ImportedReusableActivityVersion(
            item.ActivityDefinitionVersionId!,
            definitionId,
            ReusableActivityImportIdentity.ImportedVersion(source.Version, item.ConverterRevision),
            item.SourceVersionId,
            Elsa3ImportedActivityContract.Build(converted, _types, _typeDescriptors),
            // Schema 2: the contract may declare several boundary outcomes, reached through Complete nodes (D-5).
            BuildGraphManifest(converted),
            item.Dependencies.Select(dependency => dependency.TargetActivityDefinitionVersionId).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray(),
            source.CreatedAt,
            item.ConverterRevision);
        // No head: the definition has none until the publish phase publishes its first version (spec 246 FR-004).
        var authoring = new ActivityDefinitionAuthoringState
        {
            Id = ReusableActivityImportIdentity.Create("activity-authoring", definitionId),
            DefinitionId = definitionId,
            ContentAuthority = new(ActivityContentAuthorityKind.Design, "elsa3.collection-import"),
            HeadVersionId = null,
            CreatedAt = lineage.CreatedAt,
            LastModifiedAt = lineage.CreatedAt
        };
        return new(item.SourceDefinitionId, definition, version, authoring, converted.State);
    }

    private static ImportedWorkflow BuildWorkflow(
        ReusableActivityImportItem item,
        Elsa3WorkflowDefinition source,
        Elsa3WorkflowDefinition lineage,
        WorkflowDefinitionState state)
    {
        var definitionId = item.WorkflowDefinitionId!;
        var definition = new WorkflowDefinition
        {
            Id = definitionId,
            Name = lineage.Name,
            Description = lineage.Description,
            CreatedAt = lineage.CreatedAt,
            LastModifiedAt = lineage.CreatedAt
        };
        var version = new WorkflowDefinitionVersion(definitionId, ReusableActivityImportIdentity.ImportedVersion(source.Version, item.ConverterRevision), sourceCreatedAt: source.CreatedAt)
        {
            Id = item.WorkflowVersionId!,
            State = state,
            CreatedAt = source.CreatedAt,
            LastModifiedAt = source.CreatedAt
        };
        return new(item.SourceDefinitionId, item.SourceVersionId, definition, version);
    }

    /// <summary>
    /// Elsa 3 reads a declared output that no Set Output wrote as null; Elsa 4 leaves it absent, so a caller reading it would
    /// fault. The converted body therefore starts with one visible Set Output of null per declared output that accepts
    /// null, and the body's own Set Output, which runs later, replaces it. The body becomes a Sequence of those Set Outputs
    /// and the converted root, and the boundary's Done maps from the Sequence's Done. Only a structure root that completes
    /// with Done or Break (Flowchart, Sequence, Parallel, ForEach, For, While, Do) is wrapped, so the Sequence's Done is the
    /// root's and a Break passes through. Any other root keeps its own outcomes: If and Switch select theirs, and a
    /// leaf or replacement root is not wrapped either, since a leaf either is a Set Output or writes none and a replacement's body owns its outputs.
    /// An output whose type has no null (a Boolean, say) stays absent when no Set Output writes it.
    /// </summary>
    private async ValueTask<Elsa3ConvertedDefinition> WithInitialOutputsAsync(
        ReusableActivityImportItem item,
        Elsa3ConvertedDefinition converted,
        CancellationToken cancellationToken)
    {
        var state = converted.State;
        var nullable = state.Outputs.Where(output => NullPolicyDefaults.AcceptsNull(output.Type, _types, _typeDescriptors)).ToArray();
        if (nullable.Length == 0 || state.RootActivity is not { Structure.Kind: { } kind } root || !DoneCompletingStructureKinds.Contains(kind))
            return converted;

        var children = nullable.Select(output => new ActivityNode(
            ReusableActivityImportIdentity.Create("reusable-initial-output", $"{item.SourceVersionId}:{output.ReferenceKey}"),
            "elsa.intrinsic.set-output@1",
            [
                new ArgumentState("name", ArgumentValue.FromClr(output.ReferenceKey, "Literal"), null, null, null, null),
                new ArgumentState("value", ArgumentValue.FromClr(null, "Literal"), null, null, null, null)
            ],
            [])
        {
            Intrinsic = new AuthoredWorkflowIntrinsic(AuthoredWorkflowIntrinsicKind.SetOutput, output.Type)
        }).Append(root).ToArray();
        var payload = JsonSerializer.SerializeToElement(new { activities = children, variables = Array.Empty<object>() }, options: Elsa3NativeStructureBuilder.PayloadJsonOptions);
        var sequence = new ActivityNode(
            ReusableActivityImportIdentity.Create("reusable-body-sequence", item.SourceVersionId),
            await SequenceVersionIdAsync(cancellationToken),
            [],
            [],
            new ActivityNodeStructure(SequenceStructureKind, StructureSchemaVersion, payload));
        return converted with
        {
            State = state with { RootActivity = sequence },
            OutcomeMappings = converted.OutcomeMappings
                .Select(mapping => StringComparer.Ordinal.Equals(mapping.BoundaryOutcomeReferenceKey, Elsa3OutcomeKey.DoneKey)
                    ? mapping with { SourceOutcomeReferenceKey = Elsa3OutcomeKey.Done }
                    : mapping)
                .ToArray()
        };
    }

    /// <summary>The catalog version of Elsa 4's Sequence with the highest valid SemVer.</summary>
    private async ValueTask<string> SequenceVersionIdAsync(CancellationToken cancellationToken)
    {
        var definition = await activityLookup.GetDefinition(SequenceTypeKey, cancellationToken);
        var versions = await activityLookup.ListVersions(definition.Id, cancellationToken);
        return versions
            .Select(summary => (summary, valid: Elsa.Primitives.Versioning.SemVer.TryParse(summary.Version, out var semVer), semVer))
            .Where(item => item.valid)
            .OrderByDescending(item => item.semVer)
            .ThenBy(item => item.summary.Id, StringComparer.Ordinal)
            .Select(item => item.summary.Id)
            .FirstOrDefault()
            ?? throw new InvalidOperationException($"The activity catalog holds no valid version of '{SequenceTypeKey}'.");
    }

    /// <summary>
    /// The schema-2 graph manifest: the converted body, its variables (the synthesized output variables included), each
    /// declared output mapped to its variable (FR-004e) and Done mapped to the natural completion (D-5).
    /// </summary>
    internal static JsonElement BuildGraphManifest(Elsa3ConvertedDefinition converted)
    {
        var state = converted.State;
        // A variable without a value has no initial value: the manifest's initialValue is optional and an explicit null is
        // refused as a malformed expression (#5850), so that shape leaves the property out. Both shapes serialize in the
        // one pass below, so a default's JSON passes through the baseline's raw converter unchanged (ADR 0091).
        var variables = state.Variables.Select(variable =>
        {
            var type = new
            {
                alias = variable.Type.Alias,
                // The graph manifest reads the exact CollectionKind name (Single, Array, ...).
                collectionKind = variable.Type.CollectionKind.ToString()
            };
            var storageDriverKey = variable.StorageDriverType ?? "elsa.json";
            return variable.Default is null
                ? (object)new { referenceKey = variable.ReferenceKey, name = variable.Name, type, storageDriverKey }
                : new
                {
                    referenceKey = variable.ReferenceKey,
                    name = variable.Name,
                    type,
                    storageDriverKey,
                    initialValue = new
                    {
                        syntax = variable.Default.ExpressionType ?? "Literal",
                        value = variable.Default.Value
                    }
                };
        }).ToArray();
        return JsonSerializer.SerializeToElement(new
        {
            rootActivity = state.RootActivity,
            variables,
            // A converted reusable sets its outputs with its body's own Set Output nodes (spec 1244, Q3).
            outputMappings = Array.Empty<object>(),
            outcomeMappings = converted.OutcomeMappings.Select(mapping => new
            {
                sourceOutcomeReferenceKey = mapping.SourceOutcomeReferenceKey,
                boundaryOutcomeReferenceKey = mapping.BoundaryOutcomeReferenceKey
            }).ToArray()
        }, JsonOptions);
    }
}
