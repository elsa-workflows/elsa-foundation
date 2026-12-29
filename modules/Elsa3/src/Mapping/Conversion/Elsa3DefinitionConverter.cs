using System.Text.Json;
using Elsa.Workflows.Design.Core.Models;
using Elsa3.Mapping.Mappings;
using Elsa3.Mapping.Services;
using Elsa3.Models;

using Elsa3.Mapping.Resolution;

using Elsa3.Mapping.ActivityMap;
using Elsa3.Mapping.ActivityMap.Rewrites;

namespace Elsa3.Mapping.Conversion;

/// <summary>
/// Converts one Elsa 3 definition: clone → normalize → collect the memory-reference graph and lower value flow → map
/// to Elsa 4 state (spec FR-015, research R-8). Lowering runs after an activity refusal too: the definition stays
/// refused, but every script, variable and other node is still analysed, so one run reports every finding (#6231). An
/// unresolved node has no contract, so lowering reads only its expressions, and a check of the lowered tree adds nothing
/// on a node already refused. Whole-definition and node conversion share that preparation, so one rule lowers or
/// refuses every expression on both paths. Diagnostics are ordered by (JSON path, code).
/// </summary>
internal sealed class Elsa3DefinitionConverter(
    Elsa3ActivityNormalizer normalizer,
    Elsa3ActivityResolver resolver,
    Elsa3MemoryReferenceGraph memoryReferenceGraph,
    Elsa3ValueFlowLowerer valueFlowLowerer,
    Elsa3WorkflowDefinitionToState stateMapper,
    Elsa3ActivityToState activityMapper) : IElsa3DefinitionConverter, IElsa3NodeConverter
{
    public async ValueTask<Elsa3MigrationResult<Elsa3ConvertedDefinition>> ConvertAsync(
        Elsa3ConversionRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Definition.Root is null)
            return Elsa3MigrationResult<Elsa3ConvertedDefinition>.Failure(
                MappingFailed(request, new InvalidOperationException("The definition has no root activity.")));

        try
        {
            var (plan, boundaryOutcomes) = await PrepareCoreAsync(request, cancellationToken);
            if (plan.HasErrors)
                return Elsa3MigrationResult<Elsa3ConvertedDefinition>.Failure(Ordered(plan.Diagnostics));

            var state = stateMapper.Map(plan);
            var layout = BuildLayout(plan, state.RootActivity);
            // A reusable workflow is a schema-2 graph: the root's natural completion is its boundary's done (D-5). The
            // source is the reference key the root's own contract emits: a built-in's Done, or an imported reusable's
            // done (spec 246: compiling against the published contracts is what checks it). A root such as an If completes
            // with outcomes of its own and never with Done, so nothing maps (#6300).
            IReadOnlyList<Elsa3GraphOutcomeMapping> outcomeMappings = request.IsReusable && RootDoneKey(plan) is { } rootDoneKey
                ? [new Elsa3GraphOutcomeMapping(rootDoneKey, Elsa3OutcomeKey.DoneKey)]
                : [];
            return Elsa3MigrationResult<Elsa3ConvertedDefinition>.Success(
                new Elsa3ConvertedDefinition(state, boundaryOutcomes, outcomeMappings)
                {
                    Layout = layout,
                    StartedIncidentStrategy = plan.StartedIncidentStrategy,
                    StartedActivationStrategy = plan.StartedActivationStrategy
                },
                Ordered(plan.Diagnostics));
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return Elsa3MigrationResult<Elsa3ConvertedDefinition>.Failure(MappingFailed(request, exception));
        }
    }

    /// <summary>
    /// A reusable body holds Set Variable, Set Output, Correlate and Set Name as a workflow does (spec 1244). Finish is the
    /// one engine intrinsic it cannot hold: in Elsa 3 it ends the whole calling workflow from inside the activity, which
    /// Elsa 4 does not carry over (FR-013). Refusing it here names the Elsa 3 node and says how to restructure.
    /// </summary>
    private static void RefuseFinish(Elsa3ConversionPlan plan)
    {
        // A node already refused for its own reason (an End outside the root flowchart) is reported once.
        var refused = RefusedNodeIds(plan);
        foreach (var node in plan.Nodes.Values
                     .Where(node => node.Intrinsic?.Kind == AuthoredWorkflowIntrinsicKind.Finish ||
                                    node.Resolved is { Source: Elsa3ResolvedSource.Intrinsic, ActivityVersionId: Elsa3IntrinsicContracts.Finish })
                     .Where(node => !refused.Contains(node.Node.NodeId))
                     .OrderBy(node => node.JsonPath, StringComparer.Ordinal))
        {
            plan.Diagnostics.Add(Elsa3ConversionDiagnostics.ForDefinition(
                plan,
                Elsa3MigrationDiagnosticSeverity.Error,
                Elsa3ActivityDiagnosticCodes.ReusableFinishUnsupported,
                $"Reusable workflow node '{node.Node.NodeId}' ({node.Node.Type}) ends the whole workflow that uses this activity; Elsa 4 does not let an activity end its caller.",
                Elsa3ReusableGuidance.Finish,
                node.JsonPath,
                new Dictionary<string, string> { ["ActivityNodeId"] = node.Node.NodeId, ["ActivityType"] = node.Node.Type }));
        }
    }

    /// <summary>The reference key of the root's own Done; null when some completion of the root is not a Done.</summary>
    private static string? RootDoneKey(Elsa3ConversionPlan plan) =>
        plan.Find(plan.Definition.Root!)?.Resolved switch
        {
            { Source: Elsa3ResolvedSource.Replacement } => Elsa3OutcomeKey.DoneKey,
            { Outcomes: { Dynamic: not { SelectsOnEveryCompletion: true } } outcomes } when outcomes.HasPort(Elsa3ActivityOutcomes.Done) => Elsa3ActivityOutcomes.Done,
            _ => null
        };

    private static IReadOnlyList<Elsa3ConvertedNodePosition> BuildLayout(Elsa3ConversionPlan plan, ActivityNode? root)
    {
        var retainedNodeIds = RetainedNodeIds(root);
        return plan.Nodes.Values
            .Where(node => node.GraphConstruct is null && node.SynthesizedFrom is null)
            .Select(node => (NodeId: Elsa3ConversionDiagnostics.NodeId(node.Node), Position: node.Node.Metadata?.Designer?.Position))
            .Where(item => retainedNodeIds.Contains(item.NodeId) &&
                           item.Position is { } position &&
                           double.IsFinite(position.X) && double.IsFinite(position.Y))
            .Select(item => new Elsa3ConvertedNodePosition(item.NodeId, item.Position!.X, item.Position.Y))
            .OrderBy(item => item.NodeId, StringComparer.Ordinal)
            .ToArray();
    }

    private static HashSet<string> RetainedNodeIds(ActivityNode? root)
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        if (root is null)
            return result;

        result.Add(root.NodeId);
        if (root.Structure is { } structure)
            CollectNodeIds(structure.Payload, result);
        return result;
    }

    private static void CollectNodeIds(JsonElement element, ISet<string> nodeIds)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            if (element.TryGetProperty("nodeId", out var nodeId) &&
                nodeId.ValueKind == JsonValueKind.String &&
                element.TryGetProperty("activityVersionId", out _))
                nodeIds.Add(nodeId.GetString()!);

            foreach (var property in element.EnumerateObject())
                CollectNodeIds(property.Value, nodeIds);
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var child in element.EnumerateArray())
                CollectNodeIds(child, nodeIds);
        }
    }

    public async ValueTask<Elsa3MigrationResult<Elsa3NodeConversionContext>> PrepareAsync(
        Elsa3ConversionRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Definition.Root is null)
            return Elsa3MigrationResult<Elsa3NodeConversionContext>.Failure(
                MappingFailed(request, new InvalidOperationException("The definition has no root activity.")));

        try
        {
            var (plan, _) = await PrepareCoreAsync(request, cancellationToken);
            if (plan.HasErrors)
                return Elsa3MigrationResult<Elsa3NodeConversionContext>.Failure(Ordered(plan.Diagnostics));

            return Elsa3MigrationResult<Elsa3NodeConversionContext>.Success(
                new Elsa3PreparedNodeConversionContext(request, plan),
                Ordered(plan.Diagnostics.Where(diagnostic => !diagnostic.IsError)));
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return Elsa3MigrationResult<Elsa3NodeConversionContext>.Failure(MappingFailed(request, exception));
        }
    }

    public ValueTask<Elsa3MigrationResult<ActivityNode>> ConvertNodeAsync(
        Elsa3NodeConversionContext context,
        Elsa3Activity node,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(node);
        cancellationToken.ThrowIfCancellationRequested();
        if (context is not Elsa3PreparedNodeConversionContext preparedContext)
            throw new ArgumentException(
                $"The context was created by another node converter ('{context.GetType().FullName}'); prepare it with this converter's {nameof(PrepareAsync)}.",
                nameof(context));

        var plan = preparedContext.Plan;
        var nodeId = Elsa3ConversionDiagnostics.NodeId(node);
        var matches = plan.Nodes.Where(item => StringComparer.Ordinal.Equals(Elsa3ConversionDiagnostics.NodeId(item.Key), nodeId)).ToArray();
        if (matches.Length != 1)
            throw new ArgumentException(
                matches.Length == 0
                    ? $"Node '{nodeId}' is not part of the definition this context was prepared from."
                    : $"Node id '{nodeId}' is used by more than one node of the prepared definition.",
                nameof(node));

        var (prepared, nodePlan) = (matches[0].Key, matches[0].Value);
        try
        {
            var diagnostics = Ordered(plan.Diagnostics.Where(diagnostic => IsWithin(diagnostic.Path, nodePlan.JsonPath)));
            if (diagnostics.Any(diagnostic => diagnostic.IsError))
                return ValueTask.FromResult(Elsa3MigrationResult<ActivityNode>.Failure(diagnostics));

            // A FlowFork, FlowJoin or Start became connections or the start node of its flowchart; it has no node.
            if (nodePlan.GraphConstruct is not null)
                return ValueTask.FromResult(Elsa3MigrationResult<ActivityNode>.Failure(
                    Elsa3ConversionDiagnostics.Error(plan, nodePlan, Elsa3ActivityDiagnosticCodes.UnsupportedMode,
                        $"Elsa 3 '{prepared.Type}' becomes connections or the start node of its flowchart, so it has no Elsa 4 node of its own.",
                        "Convert the enclosing flowchart instead.")));

            var mapped = activityMapper.Map(plan, prepared);
            return ValueTask.FromResult(mapped is null
                ? Elsa3MigrationResult<ActivityNode>.Failure(MappingFailed(context.Request, new InvalidOperationException($"Node '{nodeId}' produced no Elsa 4 activity.")))
                : Elsa3MigrationResult<ActivityNode>.Success(mapped, diagnostics));
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return ValueTask.FromResult(Elsa3MigrationResult<ActivityNode>.Failure(MappingFailed(context.Request, exception)));
        }
    }

    /// <summary>Normalizes a clone of the request's definition and lowers its value flow: the steps both entry points share.</summary>
    private async ValueTask<(Elsa3ConversionPlan Plan, IReadOnlyList<Elsa.Activities.Design.Core.Models.ActivityOutcomeContract> BoundaryOutcomes)> PrepareCoreAsync(
        Elsa3ConversionRequest request,
        CancellationToken cancellationToken)
    {
        var clone = Clone(request.Definition);
        var plan = await normalizer.NormalizeAsync(request, clone, cancellationToken);
        var boundaryOutcomes = request.IsReusable ? Elsa3OutcomeKey.Assemble(plan) : [];
        await LowerAsync(plan, cancellationToken);
        CheckBesideRefusals(plan, Elsa3SwitchSafety.Validate);
        if (request.IsReusable)
            RefuseFinish(plan);
        return (plan, boundaryOutcomes);
    }

    /// <summary>Whether <paramref name="path"/> is the node at <paramref name="nodePath"/> or inside it.</summary>
    private static bool IsWithin(string? path, string nodePath) =>
        path is not null &&
        path.StartsWith(nodePath, StringComparison.Ordinal) &&
        (path.Length == nodePath.Length || path[nodePath.Length] is '.' or '[');

    private async ValueTask LowerAsync(Elsa3ConversionPlan plan, CancellationToken cancellationToken)
    {
        if (plan.Definition.Root is null)
            return;

        // A refusal before lowering (an unmapped activity, say) still refuses the definition, but the scan goes on, so
        // one migration run reports every script and component finding (#6231). A plan refused for its shape (duplicate
        // node ids) may not lower at all; its own refusal then stands for what lowering would have found.
        var refused = plan.HasErrors;
        Elsa3MemoryReferenceInventory inventory;
        IReadOnlyList<Elsa3MigrationDiagnostic> lowered;
        try
        {
            inventory = await memoryReferenceGraph.CollectAsync(
                plan.Definition.Root, node => ContractOf(plan, node), plan.JsonPaths, cancellationToken, plan.SourceName);
            lowered = valueFlowLowerer.Lower(plan, inventory, node => AncestorScopeNames(plan, node));
        }
        catch (Exception) when (refused && !cancellationToken.IsCancellationRequested)
        {
            return;
        }

        plan.Diagnostics.AddRange(refused ? WithoutContractlessNoise(plan, inventory, lowered) : lowered);
        await Elsa3LoopCaptures.WriteVariablesAsync(plan, resolver, cancellationToken);
        WarnBulkDispatchOuterWrites(plan);
    }

    /// <summary>
    /// A node the converter did not resolve (an unmapped activity, or a node inside one) has no contract, so lowering
    /// cannot tell its inputs from its outputs. It would read a memory reference the node carries, such as a captured
    /// output, as an unsupported shape, and a read of that output elsewhere as dangling. The node's refusal already says
    /// it needs an Elsa 4 activity, and that guidance would point elsewhere, so those findings are left out. A
    /// dangling reference no unresolved node could produce is still reported.
    /// </summary>
    private static IEnumerable<Elsa3MigrationDiagnostic> WithoutContractlessNoise(
        Elsa3ConversionPlan plan,
        Elsa3MemoryReferenceInventory inventory,
        IEnumerable<Elsa3MigrationDiagnostic> lowered)
    {
        var resolved = plan.Nodes.Values
            .Where(node => node.Resolved is not null)
            .Select(node => Elsa3ConversionDiagnostics.NodeId(node.Node))
            .ToHashSet(StringComparer.Ordinal);
        var unresolved = inventory.Nodes.Select(node => node.ActivityNodeId).Where(nodeId => !resolved.Contains(nodeId)).ToHashSet(StringComparer.Ordinal);
        if (unresolved.Count == 0)
            return lowered;
        var contractless = inventory.Occurrences
            .Where(occurrence => occurrence.Direction == Elsa3PropertyDirection.Unknown && unresolved.Contains(occurrence.ActivityNodeId))
            .ToArray();
        var contractlessMemory = contractless.Select(occurrence => occurrence.MemoryReferenceId).ToHashSet(StringComparer.Ordinal);
        var contractlessKeys = contractless.Select(occurrence => Elsa3ValueFlowLowerer.ToStableKey(occurrence.StablePropertyKey)).ToHashSet(StringComparer.Ordinal);
        return lowered.Where(diagnostic => diagnostic.Code switch
        {
            Elsa3ImportDiagnosticCodes.UnsupportedShape =>
                !diagnostic.Metadata.TryGetValue("ActivityNodeId", out var nodeId) || !unresolved.Contains(nodeId),
            Elsa3ImportDiagnosticCodes.DanglingReference =>
                !(diagnostic.Metadata.TryGetValue("MemoryReferenceId", out var memoryId) && contractlessMemory.Contains(memoryId)) &&
                !(diagnostic.Metadata.TryGetValue(Elsa3ValueFlowLowerer.AmbientKindKey, out var kind) && kind == nameof(Elsa3AmbientReferenceKind.ActivityResult) &&
                  diagnostic.Metadata.TryGetValue(Elsa3ValueFlowLowerer.AmbientKeyKey, out var key) && contractlessKeys.Contains(key)),
            _ => true
        });
    }

    /// <summary>
    /// Runs a check of the lowered tree after a refusal too, keeping only what it finds on nodes not already refused: a
    /// check that reads an unresolved node as unproven would otherwise repeat that node's own refusal.
    /// </summary>
    private static void CheckBesideRefusals(Elsa3ConversionPlan plan, Action<Elsa3ConversionPlan> check)
    {
        var refusedNodes = RefusedNodeIds(plan);
        var before = plan.Diagnostics.Count;
        check(plan);
        if (refusedNodes.Count == 0)
            return;
        for (var index = plan.Diagnostics.Count - 1; index >= before; index--)
            if (plan.Diagnostics[index].Metadata.TryGetValue("ActivityNodeId", out var nodeId) && refusedNodes.Contains(nodeId))
                plan.Diagnostics.RemoveAt(index);
    }

    /// <summary>The node ids an error diagnostic already names.</summary>
    private static HashSet<string> RefusedNodeIds(Elsa3ConversionPlan plan) =>
        plan.Diagnostics
            .Where(diagnostic => diagnostic.IsError && diagnostic.Metadata.ContainsKey("ActivityNodeId"))
            .Select(diagnostic => diagnostic.Metadata["ActivityNodeId"])
            .ToHashSet(StringComparer.Ordinal);

    /// <summary>
    /// Spec 1242 FR-020a: Elsa 3 ran a bulk dispatch's branches one at a time, Elsa 4 runs them concurrently, so a branch
    /// that writes a variable declared outside the bulk node can now lose updates. Elsa 4 allows the write and warns at
    /// publish (spec 266), so the conversion warns too and still converts. A variable a composite inside the branch
    /// declares is not an outer write.
    /// </summary>
    private static void WarnBulkDispatchOuterWrites(Elsa3ConversionPlan plan)
    {
        foreach (var bulk in plan.BulkDispatches.Values)
        {
            var inside = Descendants(bulk.Bulk).Select(Elsa3ConversionDiagnostics.NodeId).ToHashSet(StringComparer.Ordinal);
            foreach (var node in bulk.Branches.SelectMany(Descendants))
            {
                if (plan.Find(node) is not { Resolved: { } resolved } nodePlan)
                    continue;

                var written = new List<string>();
                if (nodePlan.Intrinsic is { Kind: AuthoredWorkflowIntrinsicKind.Set, Variable: { } variable } &&
                    (variable.DeclaringScopeId is null || !inside.Contains(variable.DeclaringScopeId)))
                    written.Add($"variable '{variable.ReferenceKey}'");
                // An output can only be captured into a workflow variable (the lowerer refuses a container variable).
                written.AddRange(node.AdditionalProperties
                    .Where(property => resolved.Outputs.Any(output => StringComparer.Ordinal.Equals(output.ReferenceKey, property.Key)) &&
                                       Elsa3TypedValues.TryGetExpression(property.Value, out var type, out _) &&
                                       StringComparer.Ordinal.Equals(type, "Variable"))
                    .Select(property => $"output '{plan.SourceName(node, property.Key)}' into a workflow variable"));
                if (plan.BulkDispatchBranchScriptWrites.Contains(node))
                    written.Add("variables from its script");
                if (written.Count == 0)
                    continue;

                plan.Diagnostics.Add(Elsa3ConversionDiagnostics.Warning(plan, nodePlan,
                    Elsa3ActivityDiagnosticCodes.BulkDispatchOuterWrite,
                    $"'{Elsa3ConversionDiagnostics.NodeId(node)}' in a branch of bulk dispatch '{bulk.BulkNodeId}' writes {string.Join(", ", written)}, declared outside the bulk dispatch. Elsa 3 ran the branches one at a time; Elsa 4 runs them concurrently, so a shared counter or list can lose updates.",
                    "Record each child's result in the child workflow, or compute the total after the bulk dispatch. Publishing adds Elsa 4's own ValueFlow/ConcurrentWrite warning."));
            }
        }

        static IEnumerable<Elsa3Activity> Descendants(Elsa3Activity root)
        {
            var stack = new Stack<Elsa3Activity>();
            stack.Push(root);
            while (stack.Count > 0)
            {
                var node = stack.Pop();
                yield return node;
                foreach (var child in node.Activities ?? [])
                    stack.Push(child);
            }
        }
    }

    /// <summary>
    /// The names an Elsa 4 script can read from <paramref name="node"/> other than the workflow's own variables, nearest
    /// scope first, each with the node that declares it (spec 1222 FR-031): an enclosing For's <c>index</c>, an enclosing
    /// ForEach's <c>currentItem</c> and <c>currentIndex</c>, and an enclosing container's variables.
    /// </summary>
    private static IReadOnlyList<(string Name, string ScopeNodeId)> AncestorScopeNames(Elsa3ConversionPlan plan, Elsa3Activity node)
    {
        var names = new List<(string Name, string ScopeNodeId)>();
        var parent = plan.Find(node)?.Parent;
        while (parent is not null && plan.Find(parent) is { } parentPlan)
        {
            var scopeNodeId = !string.IsNullOrWhiteSpace(parent.NodeId) ? parent.NodeId : parent.Id;
            if (parentPlan.Resolved?.ActivityTypeKey is { } typeKey &&
                Elsa3LoopVariableReferencesRewrite.PassVariables.TryGetValue(typeKey, out var passVariables))
                names.AddRange(passVariables.Values.Select(name => (name, scopeNodeId)));
            // A bulk dispatch gives its Dispatch node and branches each pass's currentItem and currentIndex (spec 1242).
            else if (StringComparer.Ordinal.Equals(parentPlan.Resolved?.ActivityTypeKey, Elsa3BuiltInActivityMap.BulkDispatchWorkflows))
            {
                names.Add(("currentItem", scopeNodeId));
                names.Add(("currentIndex", scopeNodeId));
            }

            names.AddRange(parentPlan.Variables.Select(variable => (variable.Definition.Name, scopeNodeId)));
            parent = parentPlan.Parent;
        }

        return names;

    }

    /// <summary>The node's declared contract, plus its Elsa 4 loop variables as outputs so lowering can resolve them.</summary>
    private static Elsa3NodeContract? ContractOf(Elsa3ConversionPlan plan, Elsa3Activity node)
    {
        if (plan.Find(node) is not { Resolved: { } resolved } nodePlan)
            return null;
        if (nodePlan.LoopVariables.Count == 0)
            return new Elsa3NodeContract(resolved.Inputs, resolved.Outputs);

        var loopOutputs = nodePlan.LoopVariables.Select(item => new Elsa.Activities.Design.Core.Models.OutputDefinition(
            item.Value, item.Key, new Elsa.Primitives.Models.TypeReference(Elsa.Primitives.Models.TypeAliasConvention.AnyAlias), null, item.Value, null, true));
        return new Elsa3NodeContract(resolved.Inputs, resolved.Outputs.Concat(loopOutputs).ToArray());
    }

    private static Elsa3WorkflowDefinition Clone(Elsa3WorkflowDefinition definition) =>
        // Never mutate the caller's Elsa 3 DTO. The clone is an importer-only transition object; successful mapping
        // publishes only ordinary Elsa 4 authored state.
        JsonSerializer.SerializeToElement(definition, Elsa.Serialization.Core.JsonBaseline.Options).Deserialize<Elsa3WorkflowDefinition>(Elsa.Serialization.Core.JsonBaseline.Options)
        ?? throw new JsonException("Elsa 3 workflow definition clone produced no value.");

    private static IReadOnlyList<Elsa3MigrationDiagnostic> Ordered(IEnumerable<Elsa3MigrationDiagnostic> diagnostics) =>
        diagnostics
            .OrderBy(diagnostic => diagnostic.Path ?? string.Empty, StringComparer.Ordinal)
            .ThenBy(diagnostic => diagnostic.Code, StringComparer.Ordinal)
            .ToArray();

    /// <summary>The last-resort wrapper for an unexpected exception; input never reaches it (research R-3).</summary>
    private static Elsa3MigrationDiagnostic MappingFailed(Elsa3ConversionRequest request, Exception exception)
    {
        var definitionId = string.IsNullOrWhiteSpace(request.Definition.DefinitionId) ? "<unspecified>" : request.Definition.DefinitionId;
        var metadata = request.DiagnosticMetadata.ToDictionary(item => item.Key, item => item.Value, StringComparer.Ordinal);
        if (!string.IsNullOrWhiteSpace(request.Definition.DefinitionId))
            metadata["DefinitionId"] = request.Definition.DefinitionId;
        return new Elsa3MigrationDiagnostic(
            Elsa3MigrationDiagnosticSeverity.Error,
            Elsa3MigrationDiagnosticCodes.DefinitionMappingFailed,
            $"Elsa 3 workflow definition '{definitionId}' could not be converted: the converter stopped on an error it did not expect ({exception.GetType().Name}). The cause is a definition it cannot read at all (one without a root activity, for example) or a fault in the converter, not a setting of the workflow.",
            guidance: "Check that the definition is a complete Elsa 3 export with a root activity, and export it from Elsa 3 again when it is not. Check also that the Elsa 4 host has the activities the workflow uses. When both are in order, report this finding with the definition and the error name above: the converter should have named the cause.",
            metadata: metadata);
    }
}
