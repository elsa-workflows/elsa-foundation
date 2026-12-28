using System.Text.Json;
using Elsa3.Activities.Design.Import.Contracts;
using Elsa3.Activities.Design.Import.Models;
using Elsa3.Models;

namespace Elsa3.Activities.Design.Import.Services;

/// <param name="triggers">
/// Which flagged activities are triggers (spec 246 D-6, spec 248). Without it, every activity marked
/// <c>canStartWorkflow</c> in a reusable workflow counts as a start trigger.
/// </param>
/// <param name="converterRevision">
/// The converter revision the plan's versions are numbered and identified at (<c>{n}.{R}.0</c>, #3921). Without it,
/// revision 0: the identities every import before revisions existed used.
/// </param>
internal sealed class ReusableActivityCollectionAnalyzer(
    IReusableActivityTriggerClassifier? triggers = null,
    IElsa3ConverterRevision? converterRevision = null) : IReusableActivityCollectionAnalyzer
{
    private readonly int _converterRevision = converterRevision?.Current ?? 0;

    public async ValueTask<ReusableActivityImportPlan> AnalyzeAsync(
        ReusableActivityImportCollection collection,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(collection);
        cancellationToken.ThrowIfCancellationRequested();

        var diagnostics = new List<Elsa3MigrationDiagnostic>();
        var orderedSources = collection.Definitions
            .OrderBy(x => x.Id, StringComparer.Ordinal)
            .ThenBy(x => x.DefinitionId, StringComparer.Ordinal)
            .ThenBy(x => x.Version)
            .ToArray();
        var byVersionId = new Dictionary<string, Elsa3WorkflowDefinition>(StringComparer.Ordinal);
        foreach (var group in orderedSources.GroupBy(x => x.Id, StringComparer.Ordinal))
        {
            if (string.IsNullOrWhiteSpace(group.Key) || group.Count() != 1)
            {
                diagnostics.Add(Diagnostic(
                    ReusableActivityImportDiagnosticCodes.DuplicateSourceVersion,
                    $"The export holds a workflow version without a version id, or holds version id '{group.Key}' more than once. Every workflow version in an export needs a version id of its own (the 'id' at the top of its definition), so keep one copy of each version in the export.",
                    group.Key,
                    metadata: new Dictionary<string, string> { ["count"] = group.Count().ToString() }));
                continue;
            }

            byVersionId.Add(group.Key, group.Single());
        }

        var sources = byVersionId.Values
            .OrderBy(x => x.Id, StringComparer.Ordinal)
            .ThenBy(x => x.DefinitionId, StringComparer.Ordinal)
            .ThenBy(x => x.Version)
            .ToArray();

        // One without a definition id is refused below and has no activity for a caller to name.
        var reusable = sources.Where(source => IsReusable(source) && !string.IsNullOrWhiteSpace(source.DefinitionId)).ToArray();
        var reusableByDefinition = reusable
            .GroupBy(x => x.DefinitionId, StringComparer.Ordinal)
            .ToDictionary(x => x.Key, x => x.OrderBy(y => y.Version).ThenBy(y => y.Id, StringComparer.Ordinal).ToArray(), StringComparer.Ordinal);
        var reusableByVersion = reusable
            .Where(x => !string.IsNullOrWhiteSpace(x.Id))
            .GroupBy(x => x.Id, StringComparer.Ordinal)
            .Where(x => x.Count() == 1)
            .ToDictionary(x => x.Key, x => x.Single(), StringComparer.Ordinal);
        var allByDefinition = sources
            .GroupBy(x => x.DefinitionId, StringComparer.Ordinal)
            .ToDictionary(x => x.Key, x => x.OrderBy(y => y.Version).ThenBy(y => y.Id, StringComparer.Ordinal).ToArray(), StringComparer.Ordinal);

        var alsoAsWorkflow = collection.AlsoAsWorkflow.ToHashSet(StringComparer.Ordinal);
        foreach (var definitionId in collection.AlsoAsWorkflow.Where(id => !reusableByDefinition.ContainsKey(id)))
        {
            diagnostics.Add(Diagnostic(
                ReusableActivityImportDiagnosticCodes.AlsoAsWorkflowUnknown,
                $"The import was asked to also create a workflow for reusable workflow '{definitionId}', and none of the versions to import of that definition is usable as an activity.",
                definitionId,
                guidance: "Give the definition id as the export holds it (its 'definitionId', not its name), or leave it out. A workflow that is not usable as an activity imports as a workflow already."));
        }

        var items = new List<ReusableActivityImportItem>(sources.Length);
        var triggerCache = new Dictionary<string, bool>(StringComparer.Ordinal);
        foreach (var source in sources)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var isReusable = IsReusable(source);
            var itemDiagnostics = new List<Elsa3MigrationDiagnostic>();
            var dependencies = new List<ReusableActivityDependency>();
            var rewrites = new List<ReusableActivityReferenceRewrite>();
            var directStarts = new List<ReusableActivityDirectStart>();
            var nodePaths = new Dictionary<string, string>(StringComparer.Ordinal);

            if (source.Root is null)
            {
                itemDiagnostics.Add(Diagnostic(
                    ReusableActivityImportDiagnosticCodes.InvalidSource,
                    "This Elsa 3 workflow definition has no root activity (no 'root' in the export), so there is nothing to convert.",
                    source.Id,
                    "/root",
                    guidance: "In Elsa 3, open the workflow, check that it shows its activities, save it and export it again. When the new export has no 'root' either, leave this definition out of the import."));
            }

            if (isReusable && string.IsNullOrWhiteSpace(source.DefinitionId))
            {
                itemDiagnostics.Add(Diagnostic(
                    ReusableActivityImportDiagnosticCodes.InvalidSource,
                    "This reusable workflow has no definition id (an empty 'definitionId' in the export). The workflows that use it as an activity find it by that id.",
                    source.Id,
                    guidance: "Export the workflow from Elsa 3 again. When you change the export by hand, give 'definitionId' the id the workflow has in Elsa 3."));
            }

            foreach (var (activity, path, isRoot) in EnumerateActivities(source.Root))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (string.IsNullOrWhiteSpace(activity.NodeId))
                {
                    itemDiagnostics.Add(Diagnostic(
                        ReusableActivityImportDiagnosticCodes.InvalidSource,
                        "An activity in this workflow has no node id (an empty or missing 'nodeId' in the export). The import tells the activities of a workflow apart by that id.",
                        source.Id,
                        path,
                        guidance: "In Elsa 3, open the workflow, save it and export it again. When you change the export by hand, give every activity a 'nodeId' that no other activity of the same workflow has."));
                }
                else if (!nodePaths.TryAdd(activity.NodeId, path))
                {
                    itemDiagnostics.Add(Diagnostic(
                        ReusableActivityImportDiagnosticCodes.DuplicateNodeId,
                        $"Two activities in this workflow version have the same node id '{activity.NodeId}'. The import tells the activities of a workflow apart by that id.",
                        source.Id,
                        path,
                        guidance: "In Elsa 3, open the workflow, save it and export it again. When you change the export by hand, give every activity a 'nodeId' that no other activity of the same workflow has.",
                        metadata: new Dictionary<string, string>
                        {
                            ["nodeId"] = activity.NodeId,
                            ["firstPath"] = nodePaths[activity.NodeId]
                        }));
                }

                // On a non-trigger the flag only picks the flowchart's start node, which conversion keeps (spec 248). A
                // type that resolves to no activity is let through too: conversion reports it as unmapped, with the
                // definition's other findings, and a refusal here would hide them (#6312).
                if (isReusable && activity.CustomProperties?.CanStartWorkflow == true &&
                    await IsStartTriggerAsync(activity.Type, triggerCache, cancellationToken))
                {
                    // Without a classifier nothing is known, so a custom activity that is not a trigger is refused too.
                    var unknownType = triggers is null
                        ? $" If '{activity.Type}' is not a trigger, clear 'Can start workflow' on it instead, and check that the flowchart still starts where it should: Elsa 3 then starts at the first activity nothing leads into."
                        : string.Empty;
                    directStarts.Add(new(activity.NodeId, activity.Type));
                    if (activity.Activities?.Count > 0 || activity.Connections?.Count > 0)
                    {
                        itemDiagnostics.Add(Diagnostic(
                            ReusableActivityImportDiagnosticCodes.UnsupportedTrigger,
                            $"Reusable workflow '{source.DefinitionId}' version {source.Version} starts from trigger '{activity.NodeId}' ({activity.Type}), which owns nested behavior. Elsa 4 cannot start a reusable activity from a trigger.",
                            source.Id,
                            path,
                            // A leaf trigger is refused too (UnsupportedStartTrigger), so the advice is the same: take the trigger out.
                            guidance: "Move the trigger and the activities it owns into their own Elsa 3 workflow that calls the reusable workflow, then re-export the collection." + unknownType,
                            metadata: new Dictionary<string, string> { ["nodeId"] = activity.NodeId, ["isRoot"] = isRoot.ToString() }));
                    }
                    else
                    {
                        // Spec 246 D-6: a graph activity body may not hold a trigger, so the reusable would not start the way
                        // it did in Elsa 3.
                        itemDiagnostics.Add(Diagnostic(
                            ReusableActivityImportDiagnosticCodes.UnsupportedStartTrigger,
                            $"Reusable workflow '{source.DefinitionId}' version {source.Version} starts from trigger '{activity.NodeId}' ({activity.Type}). Elsa 4 cannot start a reusable activity from a trigger.",
                            source.Id,
                            path,
                            guidance: "Move the trigger into its own Elsa 3 workflow that calls the reusable workflow, then re-export the collection." + unknownType,
                            metadata: new Dictionary<string, string> { ["nodeId"] = activity.NodeId, ["activityType"] = activity.Type }));
                    }
                }

                var reference = ReadReference(activity, reusableByDefinition);
                if (reference is null)
                    continue;

                var target = ResolveTarget(reference, reusableByVersion, reusableByDefinition, byVersionId, allByDefinition, out var resolutionCode);
                if (target is null)
                {
                    var code = resolutionCode ?? ReusableActivityImportDiagnosticCodes.MissingReference;
                    var (unresolvedMessage, unresolvedGuidance) = code == ReusableActivityImportDiagnosticCodes.MissingReference
                        ? MissingReference(activity, reference, allByDefinition)
                        : ($"Reusable workflow reference at node '{activity.NodeId}' could not be resolved to one exact reusable Elsa 3 workflow version.",
                            "Include the exact reusable target version in the analyzed collection. A workflow that is not usable as an activity cannot be used as one: call it with Dispatch Workflow or Execute Workflow instead, in Elsa 3. " +
                            "A caller that uses an output of the called workflow keeps it this way: use Execute Workflow, capture its Result into a variable of type Object, and read the output from that variable's Output member " +
                            "('getAcmeCheck().Output.AcmeTotal' for Result captured into variable 'AcmeCheck'); that capture and that read convert.");
                    itemDiagnostics.Add(Diagnostic(
                        code,
                        unresolvedMessage,
                        source.Id,
                        path,
                        guidance: unresolvedGuidance,
                        metadata: ReferenceMetadata(activity, reference),
                        dependencySourceIdentity: reference.VersionId ?? reference.DefinitionId,
                        dependencyPathKind: reference.VersionId is null
                            ? Elsa3MigrationPathSegmentKind.DependencySourceDefinition
                            : Elsa3MigrationPathSegmentKind.DependencySourceVersion));
                    continue;
                }

                var targetVersionId = ReusableActivityImportIdentity.ActivityVersion(target.DefinitionId, target.Version, _converterRevision);
                dependencies.Add(new(source.Id, target.DefinitionId, target.Id, targetVersionId, activity.NodeId));
                rewrites.Add(new(source.Id, activity.NodeId, target.Id, targetVersionId));
            }

            // A reusable that imports as its activity only leaves a dispatch of it no workflow to start. The whole tree is
            // read, slot children (a ForEach body, an If branch) included.
            if (source.Root is not null)
            {
                foreach (var dispatch in DispatchNodes(JsonSerializer.SerializeToElement(source.Root, Elsa.Serialization.Core.JsonBaseline.Options), "/root"))
                {
                    if (alsoAsWorkflow.Contains(dispatch.TargetId) || DispatchTargetIsActivity(dispatch.TargetId, allByDefinition) is not { } activityTarget)
                        continue;
                    var targetName = string.IsNullOrWhiteSpace(activityTarget.Name) ? activityTarget.DefinitionId : activityTarget.Name;
                    itemDiagnostics.Add(Diagnostic(
                        ReusableActivityImportDiagnosticCodes.DispatchTargetIsActivity,
                        $"'{dispatch.NodeId}' ({dispatch.Type}) starts workflow '{targetName}' (definition id '{activityTarget.DefinitionId}'), which is usable as an activity. " +
                        "Elsa 3 could start such a workflow as well as use it as an activity. In Elsa 4 it converts to an activity only, unless the import is asked to create a workflow for it too.",
                        source.Id,
                        dispatch.Path,
                        guidance: DispatchTargetIsActivityGuidance(targetName, activityTarget.DefinitionId),
                        metadata: new Dictionary<string, string>
                        {
                            ["nodeId"] = dispatch.NodeId,
                            ["activityType"] = dispatch.Type,
                            ["targetDefinitionId"] = activityTarget.DefinitionId
                        },
                        dependencySourceIdentity: activityTarget.DefinitionId,
                        dependencyPathKind: Elsa3MigrationPathSegmentKind.DependencySourceDefinition));
                }
            }

            var importsAsWorkflow = !isReusable || alsoAsWorkflow.Contains(source.DefinitionId);
            var canCreateReusableIdentity = isReusable && !string.IsNullOrWhiteSpace(source.DefinitionId);
            var item = new ReusableActivityImportItem(
                source.DefinitionId,
                source.Id,
                source.Version,
                SourceFingerprint(source),
                isReusable,
                importsAsWorkflow ? source.DefinitionId : null,
                importsAsWorkflow ? ReusableActivityImportIdentity.WorkflowVersion(source.Id, _converterRevision) : null,
                canCreateReusableIdentity ? ReusableActivityImportIdentity.Create("activity-definition", source.DefinitionId) : null,
                canCreateReusableIdentity ? ReusableActivityImportIdentity.ActivityVersion(source.DefinitionId, source.Version, _converterRevision) : null,
                canCreateReusableIdentity ? ReusableActivityImportIdentity.ActivityTypeKey(source.DefinitionId) : null,
                dependencies.OrderBy(x => x.NodeId, StringComparer.Ordinal).ThenBy(x => x.TargetSourceVersionId, StringComparer.Ordinal).ToArray(),
                rewrites.OrderBy(x => x.NodeId, StringComparer.Ordinal).ThenBy(x => x.TargetSourceVersionId, StringComparer.Ordinal).ToArray(),
                directStarts.OrderBy(x => x.NodeId, StringComparer.Ordinal).ToArray(),
                OrderDiagnostics(itemDiagnostics),
                _converterRevision) { SourceName = source.Name };
            items.Add(item);
            diagnostics.AddRange(item.Diagnostics);
        }

        var cycles = FindCycles(items.Where(x => x.IsReusable).ToArray());
        foreach (var cycle in cycles)
        {
            var message = $"These reusable workflow versions use each other as an activity in a circle: {string.Join(" -> ", cycle)}. Each one uses the next, and the last one uses the first again.";
            var cycleDiagnostic = Diagnostic(
                ReusableActivityImportDiagnosticCodes.DependencyCycle,
                message,
                cycle[0],
                guidance: "An activity cannot contain itself, so Elsa 4 cannot build these workflows as activities. In Elsa 3, change one of them so that it no longer uses the next one as an activity, then export again and run the migration again.",
                metadata: new Dictionary<string, string>
                {
                    ["cyclePath"] = string.Join("|", cycle),
                    ["cycleLength"] = (cycle.Count - 1).ToString()
                },
                cycle: cycle);
            diagnostics.Add(cycleDiagnostic);
            var members = cycle.Take(cycle.Count - 1).ToHashSet(StringComparer.Ordinal);
            for (var index = 0; index < items.Count; index++)
            {
                if (members.Contains(items[index].SourceVersionId))
                    items[index] = items[index] with { Diagnostics = OrderDiagnostics(items[index].Diagnostics.Append(cycleDiagnostic)) };
            }
        }

        var orderedItems = items.OrderBy(x => x.SourceVersionId, StringComparer.Ordinal).ToArray();
        var orderedDiagnostics = OrderDiagnostics(diagnostics);
        var planId = ComputePlanId(collection.CollectionId, orderedItems, orderedDiagnostics, _converterRevision);
        return new ReusableActivityImportPlan(planId, collection.CollectionId, orderedItems, orderedDiagnostics);
    }

    private static bool IsReusable(Elsa3WorkflowDefinition definition) => definition.Options?.UsableAsActivity == true;

    /// <summary>
    /// Whether a flagged activity of <paramref name="type"/> is a start trigger the reusable cannot keep: every type
    /// without a classifier, otherwise only a type the classifier knows as a trigger. Cached per type for one analysis.
    /// </summary>
    private async ValueTask<bool> IsStartTriggerAsync(string type, Dictionary<string, bool> cache, CancellationToken cancellationToken)
    {
        if (triggers is null)
            return true;
        var key = type ?? string.Empty;
        if (!cache.TryGetValue(key, out var isTrigger))
            cache[key] = isTrigger = await triggers.IsTriggerAsync(key, cancellationToken) == true;
        return isTrigger;
    }

    // Every activity, including those a container's properties embed (a ForEach body, Switch cases, #6309).
    private static IEnumerable<(Elsa3Activity Activity, string Path, bool IsRoot)> EnumerateActivities(Elsa3Activity? root) =>
        Elsa3ActivityTree.Enumerate(root, Elsa.Serialization.Core.JsonBaseline.Options);

    // A listed activity's path is /root followed by /activities/{index} segments only; an embedded one names a property.
    private static bool IsListedPath(string path) =>
        System.Text.RegularExpressions.Regex.IsMatch(path, @"^/root(/activities/\d+)*$");

    /// <summary>
    /// Built-in activities that start another workflow by its definition id. Their <c>workflowDefinitionId</c> is the
    /// workflow they dispatch, not a reusable activity they run inline, so they convert as Dispatch Workflow and their
    /// target may be a regular workflow (spec 246).
    /// </summary>
    private static readonly HashSet<string> DispatchTypes = new(StringComparer.Ordinal)
    {
        "Elsa.DispatchWorkflow",
        "Elsa.ExecuteWorkflow",
        "Elsa.BulkDispatchWorkflows"
    };

    /// <summary>
    /// The workflow whose literal definition id a dispatch, execute or bulk dispatch starts, when its newest version in
    /// the collection is usable as an activity. That version has no workflow to start unless the import also creates one:
    /// Elsa 3 started the newest, and an older regular version's workflow would run another body. A target outside the
    /// collection is left to the conversion.
    /// </summary>
    private static Elsa3WorkflowDefinition? DispatchTargetIsActivity(
        string targetId,
        IReadOnlyDictionary<string, Elsa3WorkflowDefinition[]> allByDefinition) =>
        allByDefinition.TryGetValue(targetId, out var versions) && versions.Length > 0 && IsReusable(versions[^1])
            ? versions[^1]
            : null;

    private sealed record DispatchNode(string NodeId, string Type, string TargetId, string Path);

    /// <summary>
    /// Every dispatch, execute or bulk dispatch node at any depth of an Elsa 3 activity tree that names its target by a
    /// literal <c>workflowDefinitionId</c>, with its JSON path. A target named by an expression is left to the conversion.
    /// </summary>
    private static IEnumerable<DispatchNode> DispatchNodes(JsonElement element, string path)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                if (element.TryGetProperty("type", out var type) && type.ValueKind == JsonValueKind.String && DispatchTypes.Contains(type.GetString()!))
                {
                    var targetId = element.EnumerateObject()
                        .Where(property => StringComparer.OrdinalIgnoreCase.Equals(property.Name, "workflowDefinitionId"))
                        .Select(property => ReadLiteral(property.Value))
                        .FirstOrDefault(value => !string.IsNullOrWhiteSpace(value))
                        ?.Trim();
                    var nodeId = element.TryGetProperty("nodeId", out var node) && node.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(node.GetString())
                        ? node.GetString()!
                        : path;
                    if (targetId is not null)
                        yield return new(nodeId, type.GetString()!, targetId, path);
                }

                foreach (var property in element.EnumerateObject())
                foreach (var nested in DispatchNodes(property.Value, $"{path}/{property.Name}"))
                    yield return nested;
                break;
            case JsonValueKind.Array:
                var index = 0;
                foreach (var item in element.EnumerateArray())
                foreach (var nested in DispatchNodes(item, $"{path}/{index++}"))
                    yield return nested;
                break;
        }
    }

    /// <summary>A literal string value: a plain string, or a typed value whose expression type is <c>Literal</c>, as the converter reads it.</summary>
    private static string? ReadLiteral(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.String)
            return value.GetString();
        if (value.ValueKind != JsonValueKind.Object ||
            !value.TryGetProperty("expression", out var expression) || expression.ValueKind != JsonValueKind.Object)
            return null;
        return expression.TryGetProperty("type", out var type) && type.ValueKind == JsonValueKind.String &&
               StringComparer.OrdinalIgnoreCase.Equals(type.GetString(), "Literal") &&
               expression.TryGetProperty("value", out var literal) && literal.ValueKind == JsonValueKind.String
            ? literal.GetString()
            : null;
    }

    private static ReusableReference? ReadReference(
        Elsa3Activity activity,
        IReadOnlyDictionary<string, Elsa3WorkflowDefinition[]> reusableByDefinition)
    {
        if (DispatchTypes.Contains(activity.Type))
            return null;

        var exactVersionId = ReadString(activity.AdditionalProperties, "workflowDefinitionVersionId");
        var definitionId = ReadString(activity.AdditionalProperties, "workflowDefinitionId");
        if (!string.IsNullOrWhiteSpace(exactVersionId) || !string.IsNullOrWhiteSpace(definitionId))
            return new(exactVersionId, definitionId, activity.Version);

        return reusableByDefinition.ContainsKey(activity.Type)
            ? new(null, activity.Type, activity.Version)
            : null;
    }

    /// <summary>
    /// The three ways to resolve a dispatch of a workflow that is usable as an activity, with what each costs. The last
    /// one makes the target a regular workflow, which converts under other rules: the guidance says so, because the next
    /// run can then report findings the target did not have.
    /// </summary>
    internal static string DispatchTargetIsActivityGuidance(string target, string definitionId) =>
        "Choose one and run the migration again. " +
        $"(1) Keep both uses, as Elsa 3 had them: ask the import to also create a workflow for '{target}'. Give its definition id '{definitionId}' as '--also-as-workflow {definitionId}' to the migration tool, " +
        "in 'AlsoAsWorkflow' for the import at engine start, or as the query parameter 'alsoAsWorkflow' of an upload. " +
        $"The new workflow has the id '{definitionId}' and runs the activity '{target}'. It is a workflow of its own in Elsa 4: you can see, change and publish it, and a started run has its own instance, name and correlation id. Nothing changes in Elsa 3. " +
        $"(2) Keep '{target}' an activity only: in Elsa 3, replace this activity with '{target}' used as an activity step, with the same inputs. It then runs inside this workflow instead of as a workflow instance of its own, " +
        "so this workflow waits for it and nothing runs in the background; for Bulk Dispatch Workflows use a For Each over the items with the activity in its body, which runs the items one after another. " +
        $"(3) Make '{target}' a regular workflow: in Elsa 3, clear 'Usable as activity' in its settings (in its JSON: 'options.usableAsActivity' set to false) and publish it. Do this only when no workflow uses '{target}' as an activity step; each such use is refused afterwards. " +
        $"'{target}' is then converted under the rules for a workflow, not those for a reusable one, so the next run can report new findings on it: " +
        "a Complete with several outcomes is refused (a workflow finishes with one outcome), and a caller reads its outputs from the result of the Dispatch Workflow that waits for it. " +
        "Before: Dispatch Workflow 'AcmeStartEnrich' starts 'AcmeEnrichOrder', which is usable as an activity. " +
        "After (1) and (3): the same Dispatch Workflow, which starts the workflow 'AcmeEnrichOrder'. After (2): an 'AcmeEnrichOrder' activity step in its place. " +
        "Check: with (2) the work runs inside the caller's instance and in its order; with (1) and (3) it does not.";

    /// <summary>
    /// A use of a reusable workflow whose pinned version is not in the collection: the pinned version, the versions of
    /// that definition the collection does hold, and what to export or change.
    /// </summary>
    private static (string Message, string Guidance) MissingReference(
        Elsa3Activity activity,
        ReusableReference reference,
        IReadOnlyDictionary<string, Elsa3WorkflowDefinition[]> allByDefinition)
    {
        var definitionId = reference.DefinitionId ?? activity.Type;
        var pinned = reference.Version is { } version
            ? reference.VersionId is null ? $"version {version}" : $"version {version} (version id '{reference.VersionId}')"
            : reference.VersionId is null ? "no version" : $"version id '{reference.VersionId}'";
        var held = allByDefinition.GetValueOrDefault(definitionId) ?? [];
        var holds = held.Length == 0
            ? "The export holds no version of that definition."
            : $"The export holds {(held.Length == 1 ? "version" : "versions")} {string.Join(", ", held.Select(item => $"{item.Version} ({(item.IsPublished ? "published" : "not published")})"))} of that definition, and not the pinned one.";
        var newest = held.Length == 0 ? null : held[^1];
        // The export holds the pinned version, and it is not usable as an activity: exporting it again changes nothing.
        if (reference.Version is { } pinnedVersion && held.Any(item => item.Version == pinnedVersion && !IsReusable(item) &&
                (reference.VersionId is null || StringComparer.Ordinal.Equals(item.Id, reference.VersionId))))
            return (
                $"Node '{activity.NodeId}' uses reusable workflow '{definitionId}' as an activity, pinned to {pinned}. The export holds that version, and it is not usable as an activity. " +
                "Elsa 3 has no activity of that version then, and runs the latest version it has that is usable as an activity.",
                "Choose one, export again and run the migration again. " +
                $"(1) In Elsa 3, open this workflow, update the activity to the latest published version of '{definitionId}' that is usable as an activity, and publish it. That is the version Elsa 3 already runs here, so nothing changes at run time, unless a newer version that is not published is usable as an activity: Elsa 3 then runs that one. " +
                "Check before choosing (1): the activity's inputs, outputs and outcomes in this workflow match that version. " +
                "(2) When no version is usable as an activity any more, this activity cannot run in Elsa 3 either: remove the activity or replace it. " +
                "Before: activity 'AcmeEnrichOrder' pinned to version 3, which is not usable as an activity; version 5 is. After (1): the activity uses version 5.");
        return (
            $"Node '{activity.NodeId}' uses reusable workflow '{definitionId}' as an activity, pinned to {pinned}. {holds} " +
            "Elsa 3 runs the pinned version when it has it, and the export does not show whether it has, so the conversion needs exactly that version and does not pick another one.",
            "Choose one and run the migration again. " +
            $"(1) Export the pinned version as well: export definition '{definitionId}' from Elsa 3 with all of its versions (or {pinned} of it) and add the file to the export. Nothing changes in the workflow. " +
            (newest is null
                ? "(2) When the definition no longer exists in Elsa 3, this activity cannot run there either: remove the activity or replace it, then export this workflow again. "
                : $"(2) Move this workflow to a version the export holds: in Elsa 3 open this workflow, update the activity to version {newest.Version} of '{definitionId}' (in the workflow's JSON: this activity's 'version', and its 'workflowDefinitionVersionId' when it has one, which then holds the id of that version), publish and export it again. " +
                  $"Check before choosing (2): compare {pinned} with version {newest.Version} of '{definitionId}'; the workflow then runs the newer version's logic, inputs, outputs and outcomes" +
                  (newest.IsPublished ? ". " : $", and version {newest.Version} is not published in Elsa 3, so publish it first if it is the one to use. ")) +
            "Before: activity 'AcmeEnrichOrder' pinned to version 3, export holds version 5. After (1): the export also holds version 3. After (2): the activity uses version 5.");
    }

    private static Elsa3WorkflowDefinition? ResolveTarget(
        ReusableReference reference,
        IReadOnlyDictionary<string, Elsa3WorkflowDefinition> reusableByVersion,
        IReadOnlyDictionary<string, Elsa3WorkflowDefinition[]> reusableByDefinition,
        IReadOnlyDictionary<string, Elsa3WorkflowDefinition> allByVersion,
        IReadOnlyDictionary<string, Elsa3WorkflowDefinition[]> allByDefinition,
        out string? diagnosticCode)
    {
        diagnosticCode = null;
        if (!string.IsNullOrWhiteSpace(reference.VersionId))
        {
            if (reusableByVersion.TryGetValue(reference.VersionId, out var exact))
            {
                if (!string.IsNullOrWhiteSpace(reference.DefinitionId) &&
                    !StringComparer.Ordinal.Equals(reference.DefinitionId, exact.DefinitionId))
                {
                    diagnosticCode = ReusableActivityImportDiagnosticCodes.UnsupportedReference;
                    return null;
                }
                return exact;
            }
            diagnosticCode = allByVersion.ContainsKey(reference.VersionId)
                ? ReusableActivityImportDiagnosticCodes.UnsupportedReference
                : ReusableActivityImportDiagnosticCodes.MissingReference;
            return null;
        }

        if (string.IsNullOrWhiteSpace(reference.DefinitionId))
            return null;
        if (!reusableByDefinition.TryGetValue(reference.DefinitionId, out var candidates))
        {
            diagnosticCode = allByDefinition.ContainsKey(reference.DefinitionId)
                ? ReusableActivityImportDiagnosticCodes.UnsupportedReference
                : ReusableActivityImportDiagnosticCodes.MissingReference;
            return null;
        }

        var matches = reference.Version is null
            ? candidates
            : candidates.Where(x => x.Version == reference.Version.Value).ToArray();
        if (matches.Length == 1)
            return matches[0];
        diagnosticCode = matches.Length == 0
            ? ReusableActivityImportDiagnosticCodes.MissingReference
            : ReusableActivityImportDiagnosticCodes.AmbiguousReference;
        return null;
    }

    private static string? ReadString(IDictionary<string, JsonElement> properties, string name)
    {
        if (!properties.TryGetValue(name, out var value))
            return null;
        if (value.ValueKind == JsonValueKind.String)
            return value.GetString();
        if (value.ValueKind != JsonValueKind.Object)
            return null;
        if (value.TryGetProperty("expression", out var expression) && expression.ValueKind == JsonValueKind.Object &&
            expression.TryGetProperty("value", out var expressionValue) && expressionValue.ValueKind == JsonValueKind.String)
            return expressionValue.GetString();
        return value.TryGetProperty("value", out var direct) && direct.ValueKind == JsonValueKind.String
            ? direct.GetString()
            : null;
    }

    private static IReadOnlyList<IReadOnlyList<string>> FindCycles(IReadOnlyList<ReusableActivityImportItem> items)
    {
        var graph = items.ToDictionary(
            x => x.SourceVersionId,
            x => x.Dependencies.Select(y => y.TargetSourceVersionId).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray(),
            StringComparer.Ordinal);
        var state = new Dictionary<string, byte>(StringComparer.Ordinal);
        var active = new List<string>();
        var activeIndexes = new Dictionary<string, int>(StringComparer.Ordinal);
        var cycles = new SortedDictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);

        foreach (var start in graph.Keys.Order(StringComparer.Ordinal))
        {
            if (state.GetValueOrDefault(start) != 0)
                continue;
            var frames = new Stack<TraversalFrame>();
            Enter(start, graph, state, active, activeIndexes, frames);
            while (frames.TryPeek(out var frame))
            {
                if (frame.NextIndex >= frame.Neighbors.Length)
                {
                    frames.Pop();
                    state[frame.Node] = 2;
                    activeIndexes.Remove(frame.Node);
                    active.RemoveAt(active.Count - 1);
                    continue;
                }

                var neighbor = frame.Neighbors[frame.NextIndex++];
                if (!graph.ContainsKey(neighbor))
                    continue;
                var neighborState = state.GetValueOrDefault(neighbor);
                if (neighborState == 0)
                {
                    Enter(neighbor, graph, state, active, activeIndexes, frames);
                    continue;
                }

                if (neighborState != 1 || !activeIndexes.TryGetValue(neighbor, out var cycleStart))
                    continue;
                var cycle = active.Skip(cycleStart).Append(neighbor).ToArray();
                var canonical = CanonicalizeCycle(cycle);
                cycles.TryAdd(string.Join("\u001f", canonical), canonical);
            }
        }

        return cycles.Values.ToArray();
    }

    private static void Enter(
        string node,
        IReadOnlyDictionary<string, string[]> graph,
        IDictionary<string, byte> state,
        IList<string> active,
        IDictionary<string, int> activeIndexes,
        Stack<TraversalFrame> frames)
    {
        state[node] = 1;
        activeIndexes[node] = active.Count;
        active.Add(node);
        frames.Push(new(node, graph[node]));
    }

    private static IReadOnlyList<string> CanonicalizeCycle(IReadOnlyList<string> cycle)
    {
        var body = cycle.Take(cycle.Count - 1).ToArray();
        var start = Enumerable.Range(0, body.Length)
            .OrderBy(index => body[index], StringComparer.Ordinal)
            .First();
        return Enumerable.Range(0, body.Length)
            .Select(offset => body[(start + offset) % body.Length])
            .Append(body[start])
            .ToArray();
    }

    private static string ComputePlanId(
        string collectionId,
        IReadOnlyList<ReusableActivityImportItem> items,
        IReadOnlyList<Elsa3MigrationDiagnostic> diagnostics,
        int converterRevision)
    {
        var fields = new List<string> { collectionId };
        // Revision 0 keeps the plan ids of earlier releases; a later revision is a different plan for the same input.
        if (converterRevision > 0)
            fields.AddRange(["converter-revision", converterRevision.ToString(System.Globalization.CultureInfo.InvariantCulture)]);
        foreach (var item in items)
        {
            fields.AddRange([item.SourceDefinitionId, item.SourceVersionId, item.SourceVersion.ToString(), item.SourceFingerprint, item.IsReusable.ToString(), item.ActivityDefinitionId ?? "", item.ActivityDefinitionVersionId ?? ""]);
            if (item is { IsReusable: true, WorkflowVersionId: { } alsoAsWorkflow })
                fields.AddRange(["also-as-workflow", alsoAsWorkflow]);
            foreach (var rewrite in item.Rewrites)
                fields.AddRange([rewrite.NodeId, rewrite.TargetSourceVersionId, rewrite.TargetActivityDefinitionVersionId]);
        }
        foreach (var diagnostic in diagnostics)
            fields.AddRange([diagnostic.Code, diagnostic.Path ?? "", diagnostic.Metadata.GetValueOrDefault("cyclePath") ?? ""]);
        return ReusableActivityImportIdentity.Create("plan", fields.ToArray());
    }

    private static string SourceFingerprint(Elsa3WorkflowDefinition source)
    {
        var fields = new List<object>
        {
            source.Id, source.DefinitionId, source.Name, source.Description ?? string.Empty,
            source.Version.ToString(), source.CreatedAt.ToUniversalTime().ToString("O"),
            source.ToolVersion ?? string.Empty,
            source.IsReadonly.ToString(), source.IsSystem.ToString(), source.IsLatest.ToString(), source.IsPublished.ToString(),
            source.Options?.UsableAsActivity?.ToString() ?? string.Empty,
            source.Options?.AutoUpdateConsumingWorkflows?.ToString() ?? string.Empty
        };
        if (source.Options?.IncidentStrategyType is { } strategy)
            fields.AddRange(["incident-strategy", strategy]);
        if (source.Options?.ActivationStrategyType is { } activation)
            fields.AddRange(["activation-strategy", activation]);
        if (source.Options?.ActivityCategory is { } category)
            fields.AddRange(["activity-category", category]);
        if (source.Options?.CommitStrategyName is { } commit)
            fields.AddRange(["commit-strategy", commit]);
        foreach (var input in source.Inputs ?? [])
            fields.AddRange(["input", input.Name, input.Type, input.StorageDriverType ?? string.Empty, input.DisplayName ?? string.Empty, input.Description ?? string.Empty]);
        foreach (var output in source.Outputs ?? [])
            fields.AddRange(["output", output.Name, output.Type, output.StorageDriverType ?? string.Empty, output.DisplayName ?? string.Empty, output.Description ?? string.Empty]);
        foreach (var variable in source.Variables ?? [])
            fields.AddRange(["variable", variable.Id, variable.Name, variable.TypeName, variable.IsArray.ToString(), variable.Value ?? string.Empty, variable.StorageDriverTypeName ?? string.Empty]);
        foreach (var outcome in source.Outcomes ?? [])
            fields.AddRange(["outcome", outcome]);
        foreach (var property in (source.CustomProperties ?? new Dictionary<string, JsonElement>()).OrderBy(x => x.Key, StringComparer.Ordinal))
            fields.AddRange(["workflow-property", property.Key, property.Value]);
        // An embedded activity is already hashed in its container's property, so only listed activities are visited and the
        // fingerprint of a source with a container body stays what it was before embedded activities were walked (#6309).
        foreach (var (activity, _, _) in EnumerateActivities(source.Root).Where(entry => IsListedPath(entry.Path)))
        {
            fields.AddRange([
                "activity", activity.Id, activity.NodeId, activity.Name, activity.Type, activity.Version?.ToString() ?? string.Empty,
                activity.CustomProperties?.CanStartWorkflow.ToString() ?? string.Empty,
                activity.CustomProperties?.RunAsynchronously.ToString() ?? string.Empty,
                activity.Metadata?.DisplayText ?? string.Empty,
                activity.Metadata?.Designer.Position?.X.ToString("R", System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty,
                activity.Metadata?.Designer.Position?.Y.ToString("R", System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty,
                activity.Metadata?.Designer.Size.Width.ToString("R", System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty,
                activity.Metadata?.Designer.Size.Height.ToString("R", System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty
            ]);
            foreach (var property in activity.AdditionalProperties.OrderBy(x => x.Key, StringComparer.Ordinal))
                fields.AddRange([property.Key, property.Value]);
            foreach (var property in (activity.Metadata?.AdditionalProperties ?? new Dictionary<string, JsonElement>()).OrderBy(x => x.Key, StringComparer.Ordinal))
                fields.AddRange(["activity-metadata", property.Key, property.Value]);
            foreach (var connection in activity.Connections ?? [])
                fields.AddRange(["connection", connection.Source.Activity, connection.Source.Port, connection.Target.Activity, connection.Target.Port]);
        }
        return "elsa3-source-" + Elsa.Serialization.Core.JsonHashInput.Hash(
            Elsa.Serialization.Core.JsonHashInput.ProjectOpaqueClr(new { Kind = "source", Fields = fields }, _ => null));
    }

    private static Dictionary<string, string> ReferenceMetadata(Elsa3Activity activity, ReusableReference reference) => new(StringComparer.Ordinal)
    {
        ["nodeId"] = activity.NodeId,
        ["activityType"] = activity.Type,
        ["targetDefinitionId"] = reference.DefinitionId ?? string.Empty,
        ["targetVersionId"] = reference.VersionId ?? string.Empty,
        ["targetVersion"] = reference.Version?.ToString() ?? string.Empty
    };

    private static Elsa3MigrationDiagnostic Diagnostic(
        string code,
        string message,
        string sourceVersionId,
        string? path = null,
        string? guidance = null,
        IReadOnlyDictionary<string, string>? metadata = null,
        string? dependencySourceIdentity = null,
        Elsa3MigrationPathSegmentKind dependencyPathKind = Elsa3MigrationPathSegmentKind.DependencySourceVersion,
        IReadOnlyList<string>? cycle = null) =>
        new(Elsa3MigrationDiagnosticSeverity.Error, code, message, path, guidance,
            new Dictionary<string, string>(metadata ?? new Dictionary<string, string>(), StringComparer.Ordinal)
            {
                ["SourceVersionId"] = sourceVersionId
            },
            BuildPath(sourceVersionId, path, metadata, dependencySourceIdentity, dependencyPathKind),
            cycle);

    private static IReadOnlyList<Elsa3MigrationPathSegment> BuildPath(
        string sourceVersionId,
        string? nodePath,
        IReadOnlyDictionary<string, string>? metadata,
        string? dependencySourceIdentity,
        Elsa3MigrationPathSegmentKind dependencyPathKind)
    {
        var result = new List<Elsa3MigrationPathSegment>
        {
            new(Elsa3MigrationPathSegmentKind.SourceVersion, sourceVersionId)
        };
        if (nodePath is not null)
            result.Add(new(
                Elsa3MigrationPathSegmentKind.Node,
                metadata?.GetValueOrDefault("nodeId") ?? nodePath,
                nodePath));
        if (dependencySourceIdentity is not null)
            result.Add(new(dependencyPathKind, dependencySourceIdentity));
        return result;
    }

    private static IReadOnlyList<Elsa3MigrationDiagnostic> OrderDiagnostics(IEnumerable<Elsa3MigrationDiagnostic> diagnostics) =>
        diagnostics.OrderBy(x => x.Severity)
            .ThenBy(x => x.Code, StringComparer.Ordinal)
            .ThenBy(x => x.Metadata.GetValueOrDefault("SourceVersionId"), StringComparer.Ordinal)
            .ThenBy(x => x.Path, StringComparer.Ordinal)
            .ThenBy(x => x.Metadata.GetValueOrDefault("cyclePath"), StringComparer.Ordinal)
            .ToArray();

    private sealed record ReusableReference(string? VersionId, string? DefinitionId, int? Version);
    private sealed class TraversalFrame(string node, string[] neighbors)
    {
        public string Node { get; } = node;
        public string[] Neighbors { get; } = neighbors;
        public int NextIndex { get; set; }
    }
}
