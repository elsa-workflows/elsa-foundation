extern alias ActivityContracts;

using Elsa.Expressions.JavaScript.Core.Contracts;
using System.Security.Cryptography;
using System.Reflection;
using System.Collections.ObjectModel;
using System.Text.Json;
using System.Text.Json.Serialization;
using Elsa.Expressions.Core.Models;
using Elsa.Workflows.Design.Core.Contracts;
using Elsa.Workflows.Design.Core.Models;
using Elsa.Activities.Runtime.Core.Models;
using Elsa.Activities.Design.Persistence.Core.Entities;
using Elsa.Activities.Design.Persistence.Core.Stores;
using Elsa.Primitives.Models;
using Elsa.Serialization.Core;
using Elsa.Workflows.Publishing.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Background;
using Elsa.Workflows.Runtime.Core.Constants;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Publishing.Core.Models;
using Contracts = ActivityContracts::Elsa.Activities;

namespace Elsa.Workflows.Publishing.Services;

public interface IActivityPlacementHasher
{
    string ComputeHash(byte[] canonicalOrigin);
}

public sealed class Sha256ActivityPlacementHasher : IActivityPlacementHasher
{
    public string ComputeHash(byte[] canonicalOrigin) => Convert.ToHexStringLower(SHA256.HashData(canonicalOrigin));
}

public sealed record ActivityTemplatePlacementRequest(
    ActivityDefinitionVersionPublication Publication,
    ExecutableActivityTemplate Template,
    WorkflowExecutableSourceReference SourceReference,
    ActivityInvocationOrigin InvocationOrigin,
    string ActivityTypeKey,
    IReadOnlyDictionary<string, RuntimeInputBinding> BoundaryInputBindings,
    IReadOnlyDictionary<string, RuntimeOutputCapture> BoundaryOutputCaptures,
    // #1007: when this placement is a child inside a workflow container (Sequence, Flowchart, …), the
    // container's compiled structure addresses its children by the authored node id. The boundary node
    // must therefore carry that authored node id as its ExecutableNodeId so the runtime resolves the
    // placed child; a workflow-root placement leaves this false and keeps its content-addressed id.
    bool BindBoundaryRootToAuthoredNode = false);

public sealed record ActivityTemplatePlacement(
    ExecutableNode Root,
    IReadOnlyDictionary<string, WorkflowExecutableResumeTarget> ResumeTargets,
    ExecutableLayoutSidecar LayoutSidecar,
    IReadOnlyCollection<Elsa.Activities.Runtime.Core.Models.RuntimeRequirement> RuntimeRequirements)
{
    public IReadOnlyList<WorkflowExecutableActivityPresentationRecord> ActivityPresentation { get; init; } = [];
}

public sealed class ActivityTemplateMissingRequiredInputException(Exception innerException)
    : Exception("A required activity input has no value or default.", innerException)
{
}

/// <summary>
/// Iteratively expands exact immutable templates under canonical invocation origins. Every placed
/// identity uses the full SHA-256 of a length-framed origin; readable origins remain in metadata.
/// </summary>
public sealed class ActivityTemplatePlacer(
    IActivityDefinitionVersionPublicationStore publications,
    IExecutableActivityTemplateReader templates,
    IWorkflowExecutableSourceReferenceReader sourceReferences,
    IActivityPlacementHasher placementHasher,
    IActivityStructureService activityStructureService,
    RuntimeInputBindingCompiler inputBindingCompiler,
    RuntimeOutputCaptureCompiler outputCaptureCompiler,
    IWellKnownTypeRegistry? typeRegistry = null,
    Elsa.Workflows.Design.Validations.Services.ScriptVariableReadResolver? scriptVariableReadResolver = null,
    IGlobalClrActivityMaterialReader? globalClrMaterials = null)
{
    private readonly IJavaScriptScriptOutcomeAnalyzer? _scriptOutcomeAnalyzer;
    public ActivityTemplatePlacer(IActivityDefinitionVersionPublicationStore publications, IExecutableActivityTemplateReader templates,
        IWorkflowExecutableSourceReferenceReader sourceReferences, IActivityPlacementHasher placementHasher,
        IActivityStructureService activityStructureService, RuntimeInputBindingCompiler inputBindingCompiler,
        RuntimeOutputCaptureCompiler outputCaptureCompiler, IWellKnownTypeRegistry? typeRegistry,
        Elsa.Workflows.Design.Validations.Services.ScriptVariableReadResolver? scriptVariableReadResolver,
        IJavaScriptScriptOutcomeAnalyzer? scriptOutcomeAnalyzer,
        IGlobalClrActivityMaterialReader? globalClrMaterials = null)
        : this(publications, templates, sourceReferences, placementHasher, activityStructureService,
            inputBindingCompiler, outputCaptureCompiler, typeRegistry, scriptVariableReadResolver, globalClrMaterials)
    { _scriptOutcomeAnalyzer = scriptOutcomeAnalyzer; }

    internal ActivityTemplatePlacer WithInputBindingCompiler(RuntimeInputBindingCompiler compiler) =>
        new(publications, templates, sourceReferences, placementHasher, activityStructureService, compiler,
            outputCaptureCompiler, typeRegistry, scriptVariableReadResolver, _scriptOutcomeAnalyzer, globalClrMaterials);

    private static readonly JsonSerializerOptions OccurrenceSerializerOptions = new(Elsa.Serialization.Core.JsonBaseline.Options)
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };

    private static readonly JsonSerializerOptions InvocationOriginJson = CreateInvocationOriginJson();
    private static JsonSerializerOptions CreateInvocationOriginJson()
    {
        // The existing retained placement field uses CLR names and numeric enum values.
        var options = Elsa.Serialization.Core.JsonBaseline.CreateCopy();
        options.PropertyNamingPolicy = null;
        options.MakeReadOnly();
        return options;
    }

    /// <summary>
    /// Keeps the constructor shape from before the placer gained its type registry
    /// (adding an optional parameter is binary-breaking, review checklist §E5). Without the registry, background
    /// template nodes are checked from their pinned contract; admission and the worker check their CLR type.
    /// </summary>
    public ActivityTemplatePlacer(
        IActivityDefinitionVersionPublicationStore publications,
        IExecutableActivityTemplateReader templates,
        IWorkflowExecutableSourceReferenceReader sourceReferences,
        IActivityPlacementHasher placementHasher,
        IActivityStructureService activityStructureService,
        RuntimeInputBindingCompiler inputBindingCompiler,
        RuntimeOutputCaptureCompiler outputCaptureCompiler)
        : this(publications, templates, sourceReferences, placementHasher, activityStructureService, inputBindingCompiler, outputCaptureCompiler, null)
    {
    }

    internal static ActivityTemplateDataSelectionFacts DescribeTemplateDataSelectionFacts(
        ExecutableNode root,
        IEnumerable<string> publicRequestNames,
        Elsa.Workflows.Design.Validations.Core.Models.ActivityDataSelectionDocument? source,
        IActivityStructureService? structures,
        IReadOnlyCollection<Elsa.Workflows.Publishing.Core.Models.ActivityTemplateOccurrenceCompilation>? occurrences = null)
    {
        var declarations = new Dictionary<string, IReadOnlyCollection<string>>(StringComparer.Ordinal);
        if (source is not null)
        {
            var closed = IsClosedScope(root.Descriptor);
            declarations[closed ? root.ExecutableNodeId : VariableReference.WorkflowScopeId] = source.Variables.Select(x => x.ReferenceKey).ToArray();
            if (closed && (root.ActivityContract is null ||
                           !SameKeys(source.Inputs.Select(x => x.ReferenceKey), root.ActivityContract.Inputs.Keys)))
                throw Rejected(root.AuthoredActivityId, "ActivityDataSelection/InputDeclarationMismatch", "The compiled closed body does not preserve its actual public input declarations.");
        }
        var facts = DescribeDataSelectionFacts(root, publicRequestNames, declarations, source?.RootActivity, structures);
        return DescribeOriginalLocalScopes(root, source, structures, occurrences, facts);
    }

    // Graph-local intrinsics are staged beside the boundary until dependency placement reconstructs
    // their native ancestors. Only the actual authored ancestry plus matching canonical overlays can
    // supply those scopes here. Placed-tree validation continues to derive scopes from the real tree.
    private static ActivityTemplateDataSelectionFacts DescribeOriginalLocalScopes(
        ExecutableNode root,
        Elsa.Workflows.Design.Validations.Core.Models.ActivityDataSelectionDocument? source,
        IActivityStructureService? structures,
        IReadOnlyCollection<Elsa.Workflows.Publishing.Core.Models.ActivityTemplateOccurrenceCompilation>? occurrences,
        ActivityTemplateDataSelectionFacts facts)
    {
        if (!IsClosedScope(root.Descriptor) || source?.RootActivity is null || structures is null || occurrences is null)
            return facts;
        var authored = new Dictionary<string, (ActivityNode Node, string? Parent)>(StringComparer.Ordinal);
        var pending = new Stack<(ActivityNode Node, string? Parent)>();
        pending.Push((source.RootActivity, null));
        while (pending.TryPop(out var entry))
        {
            if (!authored.TryAdd(entry.Node.NodeId, entry))
                throw Rejected(entry.Node.NodeId, "ActivityDataSelection/VariableScopeAmbiguous", "The authored scope identity is not unique.");
            foreach (var child in structures.ProjectChildren(entry.Node).SelectMany(slot => slot.Activities))
                pending.Push((child, entry.Node.NodeId));
        }
        var overlays = occurrences.GroupBy(occurrence => occurrence.OccurrenceId, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.ToArray(), StringComparer.Ordinal);
        var declarations = facts.VariableDeclarations.ToDictionary(entry => entry.Key, entry => entry.Value, StringComparer.Ordinal);
        var visible = facts.VisibleVariableScopesByConsumer.ToDictionary(entry => entry.Key, entry => entry.Value, StringComparer.Ordinal);
        foreach (var consumer in root.ChildSlots.Where(slot => slot.Name == "graph-local-nodes").SelectMany(slot => slot.Activities))
        {
            if (!authored.TryGetValue(consumer.AuthoredActivityId, out var original) ||
                !GraphLocalIntrinsics.Matches(consumer, original.Node))
                continue;
            var scopes = visible[consumer.ExecutableNodeId].ToList();
            var parentId = original.Parent;
            while (parentId is not null)
            {
                var parent = authored[parentId];
                var scopedKeys = structures.ProjectScopedVariables(parent.Node).Select(variable => variable.ReferenceKey).ToArray();
                // A loop ancestor's iteration values (#5849) are declared by the loop node like its scoped variables.
                var iterationKeys = structures.ProjectIterationVariables(parent.Node).Select(variable => variable.ReferenceKey).ToArray();
                var keys = scopedKeys.Concat(iterationKeys).ToArray();
                if (keys.Length != 0)
                {
                    if (!overlays.TryGetValue(parentId, out var candidates) || candidates.Length != 1)
                        throw Rejected(parentId, "ActivityDataSelection/VariableDeclarationUnavailable", "The native scope has no exact compiled occurrence.");
                    var payload = candidates[0].Structure?.Payload;
                    if (!SameKeys(scopedKeys, ReadCompiledVariableKeys(candidates[0].ScopeDeclarations, payload, parentId)) ||
                        !SameKeys(iterationKeys, ReadCompiledIterationValues(payload, parentId)))
                        throw Rejected(parentId, "ActivityDataSelection/VariableDeclarationMismatch", "The compiled native scope does not preserve its actual declarations.");
                    if (declarations.TryGetValue(parentId, out var existing) && !SameKeys(keys, existing))
                        throw Rejected(parentId, "ActivityDataSelection/VariableScopeAmbiguous", "The native scope collides with another declaration owner.");
                    declarations[parentId] = keys;
                    scopes.Add(parentId);
                }
                parentId = parent.Parent;
            }
            visible[consumer.ExecutableNodeId] = scopes.Distinct(StringComparer.Ordinal).ToArray();
        }
        return facts with
        {
            VariableDeclarations = new ReadOnlyDictionary<string, IReadOnlyCollection<string>>(declarations),
            VisibleVariableScopesByConsumer = new ReadOnlyDictionary<string, IReadOnlyCollection<string>>(visible)
        };
    }

    /// <summary>Projects read admission facts using the same contracts that placement/runtime scopes own.</summary>
    /// <remarks>
    /// A boundary consumes caller names and variables; only its descendants enter its closed body.
    /// Canonical compiled structure variables are written by ExecutableNodeCompiler. Authored declarations,
    /// when supplied, are projected through their actual handler and checked against that compiled contract.
    /// </remarks>
    internal static ActivityTemplateDataSelectionFacts DescribeDataSelectionFacts(
        ExecutableNode root,
        IEnumerable<string> outerRequestMembers,
        IReadOnlyDictionary<string, IReadOnlyCollection<string>>? outerVariableDeclarations = null,
        ActivityNode? authoredRoot = null,
        IActivityStructureService? structures = null)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(outerRequestMembers);
        var declarations = (outerVariableDeclarations ?? new Dictionary<string, IReadOnlyCollection<string>>())
            .ToDictionary(x => x.Key, x => (IReadOnlyCollection<string>)x.Value.ToArray(), StringComparer.Ordinal);
        var visible = new Dictionary<string, IReadOnlyCollection<string>>(StringComparer.Ordinal);
        var requests = new Dictionary<string, IReadOnlyCollection<string>>(StringComparer.Ordinal);
        var authored = new Dictionary<string, IReadOnlyCollection<string>>(StringComparer.Ordinal);
        var iteration = new Dictionary<string, IReadOnlyCollection<string>>(StringComparer.Ordinal);
        if (authoredRoot is not null && structures is not null)
        {
            var pending = new Stack<ActivityNode>();
            pending.Push(authoredRoot);
            while (pending.TryPop(out var current))
            {
                if (!authored.TryAdd(current.NodeId, structures.ProjectScopedVariables(current).Select(x => x.ReferenceKey).ToArray()))
                    throw Rejected(current.NodeId, "ActivityDataSelection/VariableScopeAmbiguous", "The authored variable scope is not unique.");
                // A loop's iteration values (spec 1222 FR-004a) are variables the loop node declares for its body only.
                // The loop supplies them per pass; its compiled structure lists their keys, checked against these.
                if (structures.ProjectIterationVariables(current) is { Count: > 0 } values)
                    iteration[current.NodeId] = values.Select(x => x.ReferenceKey).ToArray();
                foreach (var child in structures.ProjectChildren(current).SelectMany(x => x.Activities))
                    pending.Push(child);
            }
        }

        var initialScopes = declarations.ContainsKey(VariableReference.WorkflowScopeId) ? new[] { VariableReference.WorkflowScopeId } : [];
        var work = new Stack<(ExecutableNode Node, IReadOnlyCollection<string> Requests, IReadOnlyCollection<string> Scopes, bool InClosedBody)>();
        work.Push((root, outerRequestMembers.ToArray(), initialScopes, false));
        while (work.TryPop(out var current))
        {
            var node = current.Node;
            if (!visible.TryAdd(node.ExecutableNodeId, current.Scopes.ToArray()) ||
                !requests.TryAdd(node.ExecutableNodeId, current.Requests.ToArray()))
                throw Rejected(node.AuthoredActivityId, "ActivityDataSelection/ConsumerAmbiguous", "The compiled consumer identity is not unique.");

            var childRequests = current.Requests;
            IReadOnlyCollection<string> childScopes = current.Scopes;
            var inClosedBody = current.InClosedBody;
            if (IsClosedScope(node.Descriptor))
            {
                var keys = ReadGraphVariables(node.Descriptor).Select(x => x.ReferenceKey).ToArray();
                AddDeclaration(node.ExecutableNodeId, keys, node.AuthoredActivityId);
                if (node.ActivityContract is null)
                    throw Rejected(node.AuthoredActivityId, "ActivityDataSelection/InputDeclarationUnavailable", "The closed boundary has no pinned input contract.");
                childRequests = node.ActivityContract.Inputs.Keys.ToArray();
                childScopes = [node.ExecutableNodeId];
                inClosedBody = true;
                // Before placement, the graph owner uses its explicit template-local graph scope.
                // The existing remapper turns exactly these identities into the placed boundary ID.
                if (!node.Metadata.TryGetValue(RuntimeMetadataKeys.ActivityExecutionScope, out var model) ||
                    model != RuntimeMetadataKeys.ActivityExecutionScopeClosed)
                {
                    AddDeclaration(VariableReference.WorkflowScopeId, keys, node.AuthoredActivityId);
                    AddDeclaration(PlacedReferenceRemapper.LegacyGraphScopeId, keys, node.AuthoredActivityId);
                    childScopes = [node.ExecutableNodeId, VariableReference.WorkflowScopeId, PlacedReferenceRemapper.LegacyGraphScopeId];
                }
            }

            var scoped = ReadCompiledVariableKeys(node);
            var compiledIteration = ReadCompiledIterationValues(node);
            if (!current.InClosedBody && !IsClosedScope(node.Descriptor) && authored.TryGetValue(node.AuthoredActivityId, out var actual))
            {
                if (!SameKeys(actual, scoped))
                    throw Rejected(node.AuthoredActivityId, "ActivityDataSelection/VariableDeclarationMismatch", "The compiled scope does not preserve its actual authored declarations.");
                if (!SameKeys(iteration.TryGetValue(node.AuthoredActivityId, out var values) ? values : [], compiledIteration))
                    throw Rejected(node.AuthoredActivityId, "ActivityDataSelection/VariableDeclarationMismatch", "The compiled scope does not preserve its actual iteration values.");
                scoped = actual;
            }
            // Inside a closed body (a placed reusable activity) only the compiled structure remains (#5849).
            scoped = scoped.Concat(compiledIteration).ToArray();
            if (scoped.Count != 0)
            {
                AddDeclaration(node.ExecutableNodeId, scoped, node.AuthoredActivityId);
                childScopes = new[] { node.ExecutableNodeId }.Concat(childScopes).Distinct(StringComparer.Ordinal).ToArray();
            }
            foreach (var child in node.ChildSlots.SelectMany(x => x.Activities).Reverse())
                work.Push((child, childRequests, childScopes, inClosedBody));
        }
        return new(new ReadOnlyDictionary<string, IReadOnlyCollection<string>>(declarations),
            new ReadOnlyDictionary<string, IReadOnlyCollection<string>>(visible),
            new ReadOnlyDictionary<string, IReadOnlyCollection<string>>(requests));

        void AddDeclaration(string scope, IReadOnlyCollection<string> keys, string origin)
        {
            if (declarations.TryGetValue(scope, out var existing) && !SameKeys(existing, keys))
                throw Rejected(origin, "ActivityDataSelection/VariableScopeAmbiguous", "The same scope identity has different owner declarations.");
            declarations[scope] = keys.ToArray();
        }
    }

    private static IReadOnlyCollection<string> ReadCompiledVariableKeys(ExecutableNode node) =>
        ReadCompiledVariableKeys(node.Structure?.ScopeDeclarations, node.Structure?.Payload, node.AuthoredActivityId);

    private static IReadOnlyCollection<string> ReadCompiledVariableKeys(IReadOnlyList<RuntimeVariableDeclaration>? declarations,
        JsonElement? payload, string origin)
    {
        if (declarations is not null) return declarations.Select(value => value.VariableKey).ToArray();
        if (payload is not { ValueKind: JsonValueKind.Object } structure ||
            !structure.TryGetProperty("variables", out var value) || value.ValueKind == JsonValueKind.Null)
            return [];
        try
        {
            // Retained executable templates encoded canonical declarations in their structure payload.
            return (value.Deserialize<RuntimeVariableDeclaration[]>(DescriptorPayloadSerializer.Options)
                    ?? throw new JsonException()).Select(x => x.VariableKey).ToArray();
        }
        catch (Exception exception) when (exception is JsonException or ArgumentException or InvalidOperationException)
        {
            throw Rejected(origin, "ActivityDataSelection/VariableDeclarationUnavailable", "The compiled variable declarations do not match their owned contract.");
        }
    }

    private static IReadOnlyCollection<string> ReadCompiledIterationValues(ExecutableNode node) =>
        ReadCompiledIterationValues(node.Structure?.Payload, node.AuthoredActivityId);

    private static IReadOnlyCollection<string> ReadCompiledIterationValues(JsonElement? payload, string origin)
    {
        if (payload is not { ValueKind: JsonValueKind.Object } structure ||
            !structure.TryGetProperty(CompiledStructureFields.IterationValues, out var value))
            return [];
        try
        {
            // Written by ExecutableNodeCompiler.CompileStructure and the graph provider's body compiler.
            var keys = value.Deserialize<string[]>(DescriptorPayloadSerializer.Options) ?? throw new JsonException();
            return keys.Any(string.IsNullOrWhiteSpace) ? throw new JsonException() : keys;
        }
        catch (Exception exception) when (exception is JsonException or ArgumentException or InvalidOperationException)
        {
            throw Rejected(origin, "ActivityDataSelection/VariableDeclarationUnavailable", "The compiled iteration values do not match their owned contract.");
        }
    }

    private static bool SameKeys(IEnumerable<string> left, IEnumerable<string> right) =>
        left.Order(StringComparer.Ordinal).SequenceEqual(right.Order(StringComparer.Ordinal), StringComparer.Ordinal);

    private static Elsa.Workflows.Design.Validations.Core.Models.ActivityDataSelectionRejectedException Rejected(string origin, string type, string message) =>
        new([new($"{origin}/variables", type, message)]);

    public async ValueTask<ActivityTemplatePlacement> PlaceAsync(
        ActivityTemplatePlacementRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ValidateExactBinding(request.Publication, request.Template, request.SourceReference, directSelection: true);

        var generatedIds = new HashSet<string>(StringComparer.Ordinal);
        var stack = new Stack<PlacementFrame>();
        stack.Push(new(request.Publication, request.Template, request.SourceReference, request.InvocationOrigin, request.ActivityTypeKey, null, null, "activity-graph", 0, null));
        PlacementBuild? completed = null;

        while (stack.TryPeek(out var frame))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (frame.NextDependencyIndex < frame.Dependencies.Length)
            {
                var dependency = frame.Dependencies[frame.NextDependencyIndex++];
                var publication = await publications.FindAsync(dependency.DefinitionVersionId, cancellationToken)
                                  ?? throw new InvalidOperationException($"Exact activity dependency version '{dependency.DefinitionVersionId}' was not found during placement.");
                var template = await templates.FindAsync(dependency.TemplateId, cancellationToken);
                var sourceReference = await sourceReferences.FindAsync(publication.SourceReferenceId, cancellationToken);
                if ((template is null || sourceReference is null) && globalClrMaterials is not null &&
                    await globalClrMaterials.FindAsync(publication, cancellationToken) is { } global)
                {
                    template ??= global.Template;
                    sourceReference ??= global.Reference;
                }
                if (template is null)
                    throw new InvalidOperationException($"Exact activity dependency template '{dependency.TemplateId}' was not found during placement.");
                if (sourceReference is null)
                    throw new InvalidOperationException($"Exact activity dependency Source Reference '{publication.SourceReferenceId}' was not found during placement.");
                // This exact child was already closed into the immutable selected parent template. Retirement
                // blocks new direct catalog selection but does not invalidate that retained closure; revocation
                // remains the stronger placement-time policy fact.
                ValidateExactBinding(publication, template, sourceReference, directSelection: false);
                if (!StringComparer.Ordinal.Equals(dependency.TemplateHash, template.TemplateHash) ||
                    !StringComparer.Ordinal.Equals(dependency.DefinitionId, publication.DefinitionId) ||
                    !StringComparer.Ordinal.Equals(dependency.Version, publication.Version))
                    throw new InvalidOperationException($"Dependency occurrence '{dependency.OccurrenceId}' does not match its exact published template binding.");

                var childOrigin = Extend(
                    frame.Origin,
                    new(ActivityInvocationOriginSegmentKind.NestedPlacement, dependency.OccurrenceId),
                    new(ActivityInvocationOriginSegmentKind.TemplateBoundary, dependency.DefinitionVersionId));
                stack.Push(new(
                    publication,
                    template,
                    sourceReference,
                    childOrigin,
                    publication.ActivityTypeKey,
                    dependency.OccurrenceId,
                    dependency.ParentOccurrenceId,
                    dependency.ChildSlotName,
                    dependency.ChildIndex,
                    dependency.OccurrenceOverlay,
                    frame.InClosedScope || IsClosedScope(frame.Template.Root.Descriptor),
                    frame));
                continue;
            }

            PlacementBuild build;
            try
            {
                build = BuildPlacement(frame, generatedIds, request, cancellationToken);
            }
            catch (ArgumentException exception) when (IsMissingRequiredInput(exception))
            {
                throw new ActivityTemplateMissingRequiredInputException(exception);
            }
            stack.Pop();
            if (stack.TryPeek(out var parent))
                parent.Children.Add(build);
            else
                completed = build;
        }

        var result = completed ?? throw new InvalidOperationException("Activity template placement produced no root.");
        return new(
            result.Root,
            result.ResumeTargets,
            new(result.LayoutSegments),
            result.RuntimeRequirements) { ActivityPresentation = result.ActivityPresentation };
    }

    private static bool IsMissingRequiredInput(ArgumentException exception) =>
        exception.Message.StartsWith("VF-ACT-003: Activity node '", StringComparison.Ordinal) &&
        exception.Message.Contains("' omits required input '", StringComparison.Ordinal);

    private PlacementBuild BuildPlacement(
        PlacementFrame frame,
        ISet<string> generatedIds,
        ActivityTemplatePlacementRequest rootRequest,
        CancellationToken cancellationToken)
    {
        var boundaryRootId = ResolveBoundaryRootAuthoredNodeId(frame, rootRequest);
        var nodeIds = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var node in frame.Template.NodesById.Values.OrderBy(x => x.ExecutableNodeId, StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            nodeIds[node.ExecutableNodeId] =
                boundaryRootId is not null && StringComparer.Ordinal.Equals(node.ExecutableNodeId, frame.Template.Root.ExecutableNodeId)
                    ? boundaryRootId
                    : GenerateId("node", frame.Origin, $"node:{node.ExecutableNodeId}", generatedIds);
        }

        // A closed-scope body's references are template-local. They are rewritten to this placement once
        // every body occurrence has its placed identity, with the graph's own scope as the placed boundary id.
        var closedScopeId = IsClosedScope(frame.Template.Root.Descriptor)
            ? nodeIds[frame.Template.Root.ExecutableNodeId]
            : null;
        var placedNodes = new Dictionary<string, ExecutableNode>(StringComparer.Ordinal);
        var pending = new Stack<(ExecutableNode Node, bool Visited)>();
        pending.Push((frame.Template.Root, false));
        while (pending.TryPop(out var current))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!current.Visited)
            {
                pending.Push((current.Node, true));
                foreach (var child in current.Node.ChildSlots.SelectMany(x => x.Activities).Reverse())
                    pending.Push((child, false));
                continue;
            }

            var isBoundary = ReferenceEquals(current.Node, frame.Template.Root);
            var localSlot = isBoundary && closedScopeId is not null
                ? current.Node.ChildSlots.SingleOrDefault(slot => slot.Name == "graph-local-nodes")
                : null;
            if (localSlot is not null)
            {
                foreach (var local in localSlot.Activities)
                {
                    var leaf = placedNodes[local.ExecutableNodeId];
                    var placement = leaf.Descriptor.Payload;
                    frame.Children.Add(new PlacementBuild(leaf, new Dictionary<string, WorkflowExecutableResumeTarget>(), [], [],
                        frame.Origin, leaf.AuthoredActivityId, placement.GetProperty("parentOccurrenceId").GetString(),
                        placement.GetProperty("childSlotName").GetString()!, placement.GetProperty("childIndex").GetInt32()));
                }
            }
            var childSlots = current.Node.ChildSlots.Where(slot => slot != localSlot)
                .Select(slot => new ExecutableChildSlot(
                    slot.Name,
                    slot.Activities.Select(child => placedNodes[child.ExecutableNodeId]).ToArray(),
                    slot.OperatorSchedulingCapability))
                .ToList();
            if (ReferenceEquals(current.Node, frame.Template.Root) && frame.Children.Count > 0)
            {
                foreach (var slot in ReconstructOccurrenceRoots(frame.Children, closedScopeId, ReadGraphVariables(frame.Template.Root.Descriptor))
                             .GroupBy(x => x.ChildSlotName, StringComparer.Ordinal)
                             .OrderBy(x => x.Key, StringComparer.Ordinal))
                    MergeChildSlot(childSlots, slot.Key, slot.OrderBy(x => x.ChildIndex).Select(x => x.Root));
            }

            var descriptor = isBoundary
                ? StampBoundaryDescriptor(current.Node.Descriptor, frame, frame.Children, nodeIds)
                : current.Node.Descriptor;
            var metadata = current.Node.Metadata.ToDictionary(x => x.Key, x => x.Value, StringComparer.Ordinal);
            metadata["activity.invocationOrigin"] = JsonSerializer.Serialize(frame.Origin.Segments, options: InvocationOriginJson);
            metadata["activity.placementNamespace"] = placementHasher.ComputeHash(frame.Origin.ToCanonicalBytes());
            metadata["activity.templateNodeId"] = current.Node.ExecutableNodeId;
            if (isBoundary)
            {
                metadata["activity.definitionId"] = frame.Publication.DefinitionId;
                metadata["activity.definitionVersionId"] = frame.Publication.DefinitionVersionId;
                metadata["activity.version"] = frame.Publication.Version;
                metadata["activity.templateHash"] = frame.Template.TemplateHash;
                metadata["activity.sourceReferenceId"] = frame.SourceReference.SourceReferenceId;
                if (StringComparer.Ordinal.Equals(descriptor.ConsumerKey, "elsa.graph-activity"))
                    metadata["graph.templateHash"] = frame.Template.TemplateHash;
                if (closedScopeId is not null)
                    metadata[RuntimeMetadataKeys.ActivityExecutionScope] = RuntimeMetadataKeys.ActivityExecutionScopeClosed;
            }

            var inputBindings = isBoundary && stackIsRoot(frame)
                ? CompileRootInputs(current.Node, frame, rootRequest.BoundaryInputBindings)
                : isBoundary && frame.OccurrenceOverlay is not null
                    ? CompileOccurrenceInputs(current.Node, frame)
                    : current.Node.InputBindings;
            var outputCaptures = isBoundary && stackIsRoot(frame)
                ? rootRequest.BoundaryOutputCaptures
                : current.Node.OutputCaptures;
            var activityContract = isBoundary
                ? StampBoundaryContract(
                    current.Node.ActivityContract,
                    descriptor,
                    frame.ActivityTypeKey,
                    frame.Publication.Version,
                    frame.OccurrenceOverlay?.InputContracts, frame.OccurrenceOverlay?.Structure)
                : current.Node.ActivityContract;
            var indirectStateOnly = PinOccurrenceWorkflowState(current.Node, inputBindings, metadata);
            var scriptType = typeRegistry is null ? null : BackgroundEligibilitySubject.ForPinnedNode(current.Node, typeRegistry).ActivityType;
            var scriptKey = scriptType?.GetCustomAttribute<Elsa.Activities.Runtime.Core.Attributes.ActivityScriptOutcomesAttribute>(inherit: true)?.ScriptInputKey
                ?? metadata.GetValueOrDefault(RuntimeMetadataKeys.ScriptResultInputKey);
            metadata = ScriptResultMetadata.Pin(scriptKey, inputBindings, metadata, _scriptOutcomeAnalyzer,
                outputCaptures.ContainsKey("result"), current.Node.AuthoredActivityId).ToDictionary(item => item.Key, item => item.Value, StringComparer.Ordinal);
            if (frame.InClosedScope && isBoundary && frame.OccurrenceOverlay is not null)
                PinOccurrenceScriptVariableAccess(scriptKey, inputBindings, metadata);
            var placedStructure = isBoundary && frame.OccurrenceOverlay is not null
                ? frame.OccurrenceOverlay.Structure
                : current.Node.Structure;
            // Spec 1234 FR-011 as amended (#6468): a leaf body in a closed reusable graph whose every possible access is
            // indirect (a run-time member key, the constructor member, Object as a value) is placed; the capability it
            // is given there refuses every read and write of outputs and identity. A structural node keeps the full refusal.
            var structural = placedStructure is not null || childSlots.Any(slot => slot.Activities.Count > 0);
            if ((frame.InClosedScope || closedScopeId is not null || structural || current.Node.ExecutionPlacement == ActivityExecutionPlacement.Background) &&
                RegistryActivityDescriptorReader.Read(current.Node.Descriptor)?.AccessesWorkflowState == true)
                throw Rejected(current.Node.AuthoredActivityId, "VF-STATE-002", "Workflow outputs and identity require an inline leaf outside a closed reusable graph.");
            if ((frame.InClosedScope || closedScopeId is not null || structural) &&
                activityContract?.AccessesWorkflowState == true &&
                (!metadata.TryGetValue("accessesWorkflowState", out var access) || access != "false") &&
                (structural || !indirectStateOnly))
            {
                // #6477: the refusal names the step as its author knows it. A step of a reusable activity is placed as
                // an occurrence of its own template, whose root carries that template's id ('root' when the step's
                // template is source-owned), so the step is the occurrence and its owner the activity that holds it.
                var (owner, step) = isBoundary && frame.Parent is { } holder
                    ? (holder.Publication, frame.OccurrenceId!)
                    : (frame.Publication, current.Node.AuthoredActivityId);
                // The step is not a node of the workflow being published, and its id may equal one of that workflow's
                // own nodes. The message names the step; the path names the workflow's node that uses the activity.
                var usingNode = structural ? null
                    : rootRequest.InvocationOrigin.Segments.LastOrDefault(x => x.Kind == ActivityInvocationOriginSegmentKind.AuthoredNode)?.Id;
                throw Rejected(usingNode ?? step, "VF-STATE-002", structural
                    ? "Workflow outputs and identity require an inline leaf outside a closed reusable graph. Known read-only scripts remain supported."
                    : $"Step '{step}' of reusable activity '{owner.DefinitionId}' cannot use the workflow's outputs, correlation ID or instance name. " +
                      "A script step is placed in a reusable activity only when its script is a literal that does not name workflowState, eval, Function, globalThis, this, " +
                      "Reflect or a property descriptor reader and has no with block, because publication cannot otherwise tell that it leaves them alone. " +
                      "Change the script of that step, or do that work in the workflow that uses the activity.");
            }
            inputBindingCompiler.ValidateTemplateLiteralNulls(current.Node, inputBindings, activityContract);
            var placed = new ExecutableNode(
                nodeIds[current.Node.ExecutableNodeId],
                isBoundary && stackIsRoot(frame) ? rootRequest.InvocationOrigin.Segments.LastOrDefault(x => x.Kind == ActivityInvocationOriginSegmentKind.AuthoredNode)?.Id ?? current.Node.AuthoredActivityId : current.Node.AuthoredActivityId,
                isBoundary ? frame.ActivityTypeKey : current.Node.ActivityType,
                isBoundary ? frame.Publication.Version : current.Node.ActivityTypeVersion,
                descriptor,
                inputBindings,
                outputCaptures,
                metadata,
                current.Node.ExecutionPlacement,
                childSlots,
                placedStructure,
                activityContract,
                current.Node.IntrinsicKind,
                current.Node.IntrinsicVariable);
            // FR-012 (spec 1230): a background node a template provider compiled itself passes the same publication
            // check as an authored one before it reaches a pinned executable. The check reads the node as it is pinned:
            // the occurrence's bindings, stamped contract and overlay structure. A source-owned occurrence's template
            // root is the authored node itself, so being a frame's root does not make a node a reusable boundary;
            // an authored node that references a reusable definition is refused by the workflow compiler.
            if (placed.ExecutionPlacement == ActivityExecutionPlacement.Background)
                EnsureTemplateNodeBackgroundEligible(placed);
            placedNodes[current.Node.ExecutableNodeId] = placed;
        }

        var resumeTargets = new Dictionary<string, WorkflowExecutableResumeTarget>(StringComparer.Ordinal);
        foreach (var target in frame.Template.ResumeTargets.OrderBy(x => x.Key, StringComparer.Ordinal))
        {
            var id = GenerateId("resume", frame.Origin, $"resume:{target.Key}", generatedIds);
            resumeTargets.Add(id, target.Value with
            {
                ResumeTargetId = id,
                ExecutableNodeId = nodeIds[target.Value.ExecutableNodeId],
                LocalResumeTargetId = target.Value.LocalResumeTargetId ?? target.Value.ResumeTargetId
            });
        }
        foreach (var child in frame.Children)
            foreach (var target in child.ResumeTargets)
                resumeTargets.Add(target.Key, target.Value);

        var layoutSegments = new List<ExecutableLayoutBoundarySegment>();
        var sourceSegment = frame.SourceReference.LayoutSidecar.BoundarySegments.FirstOrDefault();
        var records = (sourceSegment?.Records ?? [])
            .Select(record => record with
            {
                ExecutableNodeId = nodeIds.GetValueOrDefault(record.TemplateNodeId, record.ExecutableNodeId)
            })
            .ToArray();
        var layoutId = GenerateId("layout", frame.Origin, "layout:boundary", generatedIds);
        layoutSegments.Add(new(
            layoutId,
            frame.Origin,
            frame.Template.TemplateHash,
            records,
            frame.Children.Where(x => x.LayoutSegments.Count > 0).Select(x => x.Origin).ToArray()));
        layoutSegments.AddRange(frame.Children.SelectMany(x => x.LayoutSegments));

        // Only this exact template's identities may be mapped. Unknown authored metadata must
        // never fall through to an outer node or another invocation of the same template.
        var presentationIdentities = new Dictionary<string, string>(nodeIds, StringComparer.Ordinal);
        foreach (var child in frame.Children)
            if (child.OccurrenceId is not null)
                presentationIdentities[child.OccurrenceId] = child.Root.ExecutableNodeId;
        var presentation = frame.Children.SelectMany(child => child.ActivityPresentation)
            .Concat(frame.SourceReference.ActivityPresentation
                .Where(record => presentationIdentities.ContainsKey(record.ExecutableNodeId))
                .Select(record => record with { ExecutableNodeId = presentationIdentities[record.ExecutableNodeId] }))
            .GroupBy(record => record.ExecutableNodeId, StringComparer.Ordinal)
            .Select(group => group.Last())
            .ToArray();

        var requirements = frame.Template.RuntimeRequirements
            .Concat(frame.Children.SelectMany(x => x.RuntimeRequirements))
            .Distinct()
            .OrderBy(x => x.ConsumerKey, StringComparer.Ordinal)
            .ThenBy(x => x.SchemaVersion, StringComparer.Ordinal)
            .ToArray();
        return new(
            placedNodes[frame.Template.Root.ExecutableNodeId],
            resumeTargets,
            layoutSegments,
            requirements,
            frame.Origin,
            frame.OccurrenceId,
            frame.ParentOccurrenceId,
            frame.ChildSlotName,
            frame.ChildIndex,
            frame.OccurrenceOverlay,
            presentation);

        static bool stackIsRoot(PlacementFrame candidate) => candidate.OccurrenceId is null;
    }

    private IReadOnlyList<PlacementBuild> ReconstructOccurrenceRoots(
        IReadOnlyList<PlacementBuild> occurrences,
        string? closedScopeId,
        IReadOnlyCollection<GraphVariableCaptureTarget> graphVariables)
    {
        if (occurrences.Count == 0)
            return [];

        var byId = occurrences.ToDictionary(
            x => x.OccurrenceId ?? throw new InvalidOperationException("A nested placement occurrence must have an identity."),
            StringComparer.Ordinal);
        // A body occurrence is authored under its occurrence id, which is the body node id its siblings refer to.
        var occurrenceNodeIds = closedScopeId is null
            ? null
            : byId.ToDictionary(x => x.Key, x => x.Value.Root.ExecutableNodeId, StringComparer.Ordinal);
        var children = occurrences
            .Where(x => x.ParentOccurrenceId is not null)
            .GroupBy(x => x.ParentOccurrenceId!, StringComparer.Ordinal)
            .ToDictionary(x => x.Key, x => x.ToArray(), StringComparer.Ordinal);
        foreach (var parentId in children.Keys)
            if (!byId.ContainsKey(parentId))
                throw new InvalidOperationException($"Activity placement occurrence '{parentId}' is not present in the exact template dependency set.");

        var remaining = occurrences.ToDictionary(
            x => x.OccurrenceId!,
            x => children.GetValueOrDefault(x.OccurrenceId!, []).Length,
            StringComparer.Ordinal);
        var ready = new Queue<string>(remaining.Where(x => x.Value == 0).Select(x => x.Key).Order(StringComparer.Ordinal));
        var rebuilt = new Dictionary<string, PlacementBuild>(StringComparer.Ordinal);
        while (ready.TryDequeue(out var occurrenceId))
        {
            var occurrence = byId[occurrenceId];
            var pinnedRoot = MemberReadSelectionPinner.PinOccurrence(occurrence.Root, occurrenceId, occurrence.OccurrenceOverlay?.MemberReads);
            var root = occurrenceNodeIds is null
                ? pinnedRoot
                : CompileGraphVariableCaptures(
                    PlacedReferenceRemapper.Remap(pinnedRoot, occurrenceNodeIds, closedScopeId!),
                    occurrence,
                    graphVariables,
                    closedScopeId!);
            if (children.TryGetValue(occurrenceId, out var authoredChildren))
            {
                var childSlots = root.ChildSlots.ToList();
                foreach (var slot in authoredChildren
                             .GroupBy(x => x.ChildSlotName, StringComparer.Ordinal)
                             .OrderBy(x => x.Key, StringComparer.Ordinal))
                    MergeChildSlot(childSlots, slot.Key, slot.OrderBy(x => x.ChildIndex).Select(x => rebuilt[x.OccurrenceId!].Root));
                var placedNodeIds = authoredChildren.ToDictionary(
                    x => x.OccurrenceId!,
                    x => rebuilt[x.OccurrenceId!].Root.ExecutableNodeId,
                    StringComparer.Ordinal);
                root = CloneWithChildSlots(root, childSlots, RewriteStructure(root.Structure, placedNodeIds));
            }

            rebuilt.Add(occurrenceId, occurrence with { Root = root });
            if (occurrence.ParentOccurrenceId is null)
                continue;
            remaining[occurrence.ParentOccurrenceId]--;
            if (remaining[occurrence.ParentOccurrenceId] == 0)
                ready.Enqueue(occurrence.ParentOccurrenceId);
        }

        if (rebuilt.Count != occurrences.Count)
            throw new InvalidOperationException("Activity placement occurrence structure contains a cycle.");
        return occurrences
            .Where(x => x.ParentOccurrenceId is null)
            .OrderBy(x => x.ChildSlotName, StringComparer.Ordinal)
            .ThenBy(x => x.ChildIndex)
            .Select(x => rebuilt[x.OccurrenceId!])
            .ToArray();
    }

    // Occurrence inputs replace the source template's bindings after authored bodies are analyzed. The placed body needs
    // its own variable plan. Resolve names in the closed graph at run time, as for variable reads in occurrence inputs.
    private void PinOccurrenceScriptVariableAccess(string? scriptKey, IReadOnlyDictionary<string, RuntimeInputBinding> inputs,
        Dictionary<string, string> metadata)
    {
        metadata.Remove(RuntimeMetadataKeys.ScriptBodyReadPlan);
        if (scriptKey is null ||
            !inputs.TryGetValue(scriptKey, out var binding) || binding.LiteralValue is not { ValueKind: JsonValueKind.String } script ||
            scriptVariableReadResolver?.Analyze("JavaScript", script.GetString()!, scriptBody: true) is not { } analysis ||
            !analysis.ReadsVariables && analysis.MayWriteNames.Count == 0 && !analysis.HasComputedWrite)
            return;

        var plan = new ScriptBodyReadPlan(scriptKey, "JavaScript",
            new Dictionary<string, VariableExpressionParameterBinding>(StringComparer.Ordinal), new VariableReadFallback([]));
        metadata[RuntimeMetadataKeys.ScriptBodyReadPlan] = plan.Serialize();
    }

    /// <summary>Pins the occurrence's workflow-state effects; true when every access its literal script may make is indirect.</summary>
    private bool PinOccurrenceWorkflowState(ExecutableNode source, IReadOnlyDictionary<string, RuntimeInputBinding> inputs,
        Dictionary<string, string> metadata)
    {
        var type = typeRegistry is null ? null : BackgroundEligibilitySubject.ForPinnedNode(source, typeRegistry).ActivityType;
        if (type is not null && Elsa.Activities.Runtime.Core.Attributes.AccessesWorkflowStateAttribute.IsAccessedBy(type) &&
            source.ActivityContract?.AccessesWorkflowState != true)
            throw Rejected(source.AuthoredActivityId, "VF-STATE-002", "The activity's workflow-state capability must be independently pinned.");
        if (source.ActivityContract?.AccessesWorkflowState != true)
            return false;
        var effects = new ScriptWorkflowStateEffects { AccessesState = true, Conservative = true };
        if (type is not null &&
                 type.GetCustomAttribute<Elsa.Activities.Runtime.Core.Attributes.ActivityScriptOutcomesAttribute>(inherit: true)?.ScriptInputKey is { } key &&
                 inputs.TryGetValue(key, out var binding) && binding.LiteralValue is { ValueKind: JsonValueKind.String } script)
            effects = scriptVariableReadResolver?.Analyze("JavaScript", script.GetString()!, scriptBody: true)?.WorkflowState ?? effects;
        if (type is not null && Elsa.Activities.Runtime.Core.Attributes.AccessesWorkflowStateAttribute.IsDeclaredBy(type))
            effects = effects with { AccessesState = true, Conservative = true, IndirectOnly = false };
        if (effects.HasInvalidLiteralCall)
            throw Rejected(source.AuthoredActivityId, "VF-STATE-001", "A workflow-state call has invalid literal arguments or an undefined payload.");
        metadata["accessesWorkflowState"] = effects.AccessesState ? "true" : "false";
        metadata["workflowStateEffects"] = JsonSerializer.Serialize(effects, OccurrenceSerializerOptions);
        return effects.IndirectOnly;
    }

    private void EnsureTemplateNodeBackgroundEligible(ExecutableNode node)
    {
        var subject = typeRegistry is null
            ? BackgroundEligibilitySubject.ForPinnedNode(node, activityType: null)
            : BackgroundEligibilitySubject.ForPinnedNode(node, typeRegistry);
        // A publishing shell need not host the runtime types a template provider pins (an agent designed without the
        // agent runtime): what the contract shows is checked here, the CLR-type criteria at admission and on the worker.
        if (BackgroundEligibility.CheckPublication(subject with { TypeCheckedAtRunTime = subject.ActivityType is null }) is { } refusal)
            throw new InvalidOperationException(refusal.Message);
    }

    // A closed-scope body node's authored outputs capture into the graph's own variables.
    private ExecutableNode CompileGraphVariableCaptures(
        ExecutableNode root,
        PlacementBuild occurrence,
        IReadOnlyCollection<GraphVariableCaptureTarget> graphVariables,
        string graphScopeId)
    {
        if (occurrence.OccurrenceOverlay?.OutputBindings is not { } outputBindings)
            return root;

        var outputStates = outputBindings.Deserialize<ArgumentState[]>(OccurrenceSerializerOptions) ?? [];
        if (outputStates.Length == 0)
            return root;
        var contract = root.ActivityContract
            ?? throw new InvalidOperationException($"Occurrence '{occurrence.OccurrenceId}' captures outputs but its exact template root has no pinned activity contract.");
        var captures = root.OutputCaptures.ToDictionary(x => x.Key, x => x.Value, StringComparer.Ordinal);
        foreach (var (key, capture) in outputCaptureCompiler.CompileGraphVariableOutputs(
                     occurrence.OccurrenceId!,
                     contract.Result.Projections.Values.ToArray(),
                     outputStates,
                     graphVariables,
                     graphScopeId))
            captures[key] = capture;

        var metadata = ScriptResultMetadata.Pin(root.Metadata.GetValueOrDefault(RuntimeMetadataKeys.ScriptResultInputKey),
            root.InputBindings, root.Metadata, _scriptOutcomeAnalyzer, captures.ContainsKey("result"), root.AuthoredActivityId);

        return new ExecutableNode(
            root.ExecutableNodeId,
            root.AuthoredActivityId,
            root.ActivityType,
            root.ActivityTypeVersion,
            root.Descriptor,
            root.InputBindings,
            captures,
            metadata,
            root.ExecutionPlacement,
            root.ChildSlots,
            root.Structure,
            root.ActivityContract,
            root.IntrinsicKind,
            root.IntrinsicVariable);
    }

    private static IReadOnlyCollection<GraphVariableCaptureTarget> ReadGraphVariables(RuntimeActivityDescriptor descriptor)
    {
        if (descriptor.Payload.ValueKind != JsonValueKind.Object ||
            !descriptor.Payload.TryGetProperty("variables", out var variables) ||
            variables.ValueKind != JsonValueKind.Array)
            return [];

        return variables.EnumerateArray()
            .Select(variable => new GraphVariableCaptureTarget(
                variable.GetProperty("referenceKey").GetString()!,
                variable.TryGetProperty("name", out var name) ? name.GetString() ?? string.Empty : string.Empty,
                variable.GetProperty("type").Clone(),
                variable.GetProperty("storageDriverKey").GetString()!))
            .ToArray();
    }

    private static bool IsClosedScope(RuntimeActivityDescriptor descriptor) =>
        descriptor.Payload.ValueKind == JsonValueKind.Object &&
        descriptor.Payload.TryGetProperty("scopeModel", out var scopeModel) &&
        scopeModel.ValueKind == JsonValueKind.String &&
        StringComparer.Ordinal.Equals(scopeModel.GetString(), RuntimeMetadataKeys.ActivityExecutionScopeClosed);

    private static void MergeChildSlot(
        IList<ExecutableChildSlot> slots,
        string slotName,
        IEnumerable<ExecutableNode> authoredChildren)
    {
        var existingIndex = slots.ToList().FindIndex(x => StringComparer.Ordinal.Equals(x.Name, slotName));
        var existing = existingIndex < 0 ? [] : slots[existingIndex].Activities;
        var capability = existingIndex < 0 ? null : slots[existingIndex].OperatorSchedulingCapability;
        var merged = new ExecutableChildSlot(slotName, existing.Concat(authoredChildren).ToArray(), capability);
        if (existingIndex < 0)
            slots.Add(merged);
        else
            slots[existingIndex] = merged;
    }

    private static Elsa.Activities.Runtime.Core.Models.ActivityContract? StampBoundaryContract(
        Elsa.Activities.Runtime.Core.Models.ActivityContract? contract,
        RuntimeActivityDescriptor descriptor,
        string activityTypeKey,
        string activityVersion,
        IReadOnlyList<ActivityInputContract>? inputContracts = null,
        ExecutableActivityStructure? structure = null)
    {
        if (contract is null)
            return null;

        return new Elsa.Activities.Runtime.Core.Models.ActivityContract(
            activityTypeKey,
            activityVersion,
            contract.DescriptorKind,
            descriptor.Payload,
            inputContracts ?? contract.Inputs.Values.ToArray(),
            contract.Result,
            inputContracts is null ? contract.Outcomes : contract.Outcomes.Union(ActivityOutcomeProjection.ForStructure(structure), StringComparer.Ordinal).ToArray(),
            contract.Activation,
            contract.SideEffectProfile,
            // Spec 1230: keep the type's background declaration, or a background leaf placed as an occurrence root
            // would be pinned as not background-safe and refused at admission.
            contract.SupportsBackgroundExecution, contract.AccessesUndeclaredVariables, contract.AccessesWorkflowState);
    }

    private static ExecutableNode CloneWithChildSlots(
        ExecutableNode node,
        IReadOnlyCollection<ExecutableChildSlot> childSlots,
        ExecutableActivityStructure? structure) => new(
        node.ExecutableNodeId,
        node.AuthoredActivityId,
        node.ActivityType,
        node.ActivityTypeVersion,
        node.Descriptor,
        node.InputBindings,
        node.OutputCaptures,
        node.Metadata,
        node.ExecutionPlacement,
        childSlots,
        structure,
        node.ActivityContract,
        node.IntrinsicKind,
        node.IntrinsicVariable);

    private IReadOnlyDictionary<string, RuntimeInputBinding> CompileRootInputs(
        ExecutableNode templateRoot,
        PlacementFrame frame,
        IReadOnlyDictionary<string, RuntimeInputBinding> supplied)
    {
        var missing = frame.Publication.Contract.Inputs.Where(input => !supplied.ContainsKey(input.ReferenceKey)).ToArray();
        if (missing.Length == 0) return supplied;
        var completed = new Dictionary<string, RuntimeInputBinding>(supplied, StringComparer.Ordinal);
        if (templateRoot.Descriptor.ConsumerKey is WellKnownRuntimeActivityConsumers.ClrActivity or Contracts.ActivityRegistry.CatalogConsumer)
        {
            var pinned = templateRoot.ActivityContract
                ?? throw new InvalidOperationException("A class-backed template root requires its pinned input contract.");
            var contracts = missing.Select(input => pinned.Inputs.TryGetValue(input.ReferenceKey, out var contract)
                ? contract : throw new InvalidOperationException("The public input has no pinned input contract."));
            foreach (var binding in inputBindingCompiler.CompileAll(templateRoot.AuthoredActivityId, contracts, []))
                completed.Add(binding.Key, binding.Value);
        }
        else
        {
            foreach (var input in missing)
                completed.Add(input.ReferenceKey, inputBindingCompiler.CompileUnboundPublishedBoundaryInput(templateRoot.AuthoredActivityId, input, templateRoot.Descriptor));
        }
        return completed;
    }

    private IReadOnlyDictionary<string, RuntimeInputBinding> CompileOccurrenceInputs(
        ExecutableNode templateRoot,
        PlacementFrame frame)
    {
        var overlay = frame.OccurrenceOverlay!;
        var inputStates = RuntimeInputBindingCompiler.ReadOccurrenceInputStates(overlay.InputBindings);
        HashSet<string>? deferred = null;
        if (templateRoot.Descriptor.ConsumerKey == WellKnownRuntimeActivityConsumers.GraphActivity)
        {
            deferred = frame.Publication.Contract.Inputs.Where(input =>
                RuntimeInputBindingCompiler.UsesReusableExpressionDefault(templateRoot.Descriptor, input))
                .Select(input => input.ReferenceKey).ToHashSet(StringComparer.Ordinal);
            inputStates = inputStates.Where(state => !deferred.Contains(state.ReferenceKey) || !RuntimeInputBindingCompiler.IsDefaultRequest(state.Value)).ToArray();
            deferred.ExceptWith(inputStates.Select(state => state.ReferenceKey));
        }
        if (frame.InClosedScope)
            inputStates = inputStates.Select(ToGraphInputRead).ToArray();
        var contract = templateRoot.ActivityContract;
        if (contract is null)
        {
            if (!inputStates.Any())
                return templateRoot.InputBindings;

            throw new InvalidOperationException(
                $"Occurrence '{frame.OccurrenceId}' carries authored inputs but its exact template root has no pinned activity contract.");
        }

        // An occurrence inside a reusable activity is authored like any node, so the same secret refusals apply
        // to it against its template root's activity kind and type.
        inputBindingCompiler.EnsureSecretBindingsAdmissible(frame.OccurrenceId!, templateRoot, inputStates);
        IEnumerable<ActivityInputContract> inputContracts = overlay.InputContracts ?? contract.Inputs.Values.ToArray();
        if (deferred is { Count: > 0 })
            inputContracts = inputContracts.Where(input => !deferred.Contains(input.Key));
        var compiler = inputBindingCompiler.ForPlacedOccurrence(templateRoot, frame.OccurrenceId!);
        return MarkScriptReads(compiler.CompileAll(frame.OccurrenceId!, inputContracts, inputStates));
    }

    /// <summary>
    /// An occurrence's inputs are compiled here, without the authored scopes publish pins against, so a script that
    /// reads variables gets the fallback marker with no candidate list: every read it makes, literal or computed, is
    /// served and recorded by the run-time lookup over the variables visible to the occurrence (spec 1222 FR-008, FR-010).
    /// </summary>
    private IReadOnlyDictionary<string, RuntimeInputBinding> MarkScriptReads(IReadOnlyDictionary<string, RuntimeInputBinding> bindings)
    {
        if (scriptVariableReadResolver is null)
            return bindings;

        var marked = new Dictionary<string, RuntimeInputBinding>(StringComparer.Ordinal);
        foreach (var (key, binding) in bindings)
        {
            if (binding.Expression is not { } expression || !scriptVariableReadResolver.Supports(expression.Language) ||
                scriptVariableReadResolver.Analyze(expression.Language, expression.Expression) is not { } analysis)
            {
                marked[key] = binding;
                continue;
            }
            if (analysis.WorkflowState.ReferencesCapability)
                throw Rejected(binding.InputName, "VF-STATE-002", "Input expressions cannot access body workflow state. Use an inline leaf body.");
            if (!analysis.ReadsVariables || expression.VariableReadFallback is not null)
            {
                marked[key] = binding;
                continue;
            }

            marked[key] = new RuntimeInputBinding(
                binding.InputName,
                binding.TargetType,
                binding.EffectivePolicy,
                binding.Source,
                binding.Selection,
                binding.Literal,
                binding.WorkflowRequest,
                binding.Variable,
                binding.ActivityResult,
                new RuntimeExpressionBinding(
                    expression.Language,
                    expression.Expression,
                    expression.ResultType,
                    expression.Metadata,
                    expression.Parameters,
                    expression.Options,
                    expression.CapabilityProfile,
                    expression.ParameterConversionPlans,
                    new VariableReadFallback([])),
                binding.Metadata,
                binding.ConversionPlan,
                binding.ConversionRequest,
                binding.Secret);
        }

        return marked;
    }

    // Studio picks a graph input as Input {referenceKey}. Inside a closed-scope body the request is the
    // graph's own inputs, keyed by reference key, so the pick is a request read of that key.
    private static ArgumentState ToGraphInputRead(ArgumentState state) => InputReadLowering.Lower(state, referenceKey => referenceKey);

    private ExecutableActivityStructure? RewriteStructure(
        ExecutableActivityStructure? structure,
        IReadOnlyDictionary<string, string> placedNodeIds)
    {
        if (structure is null)
            return null;

        // The remapper sees module data, with historical compiled declarations and iteration names removed and
        // restored after routing. A modern module's own variables member travels through its remapper untouched.
        var payload = structure.Payload;
        var owned = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        if (payload.ValueKind == JsonValueKind.Object)
        {
            var routed = payload.EnumerateObject().ToDictionary(x => x.Name, x => x.Value.Clone(), StringComparer.Ordinal);
            if (routed.Remove(CompiledStructureFields.IterationValues, out var iterations))
                owned[CompiledStructureFields.IterationValues] = iterations;
            if (structure.ScopeDeclarations is null && routed.Remove("variables", out var legacyVariables))
                owned["variables"] = legacyVariables;
            if (owned.Count != 0)
                payload = JsonSerializer.SerializeToElement(routed, options: DescriptorPayloadSerializer.Options);
        }

        var rewritten = activityStructureService.RemapExecutableStructure(
            new ActivityNodeStructure(structure.Kind, structure.SchemaVersion, payload),
            placedNodeIds);
        if (owned.Count == 0)
            return new(rewritten.Kind, rewritten.SchemaVersion, rewritten.Payload) { ScopeDeclarations = structure.ScopeDeclarations };
        if (rewritten.Payload.ValueKind != JsonValueKind.Object)
            throw new InvalidOperationException($"Structure '{rewritten.Kind}@{rewritten.SchemaVersion}' remapped to a non-object payload.");
        var restored = rewritten.Payload.EnumerateObject().ToDictionary(x => x.Name, x => x.Value.Clone(), StringComparer.Ordinal);
        foreach (var (field, value) in owned)
            restored[field] = value;
        return new(rewritten.Kind, rewritten.SchemaVersion, JsonSerializer.SerializeToElement(restored, options: DescriptorPayloadSerializer.Options))
        {
            ScopeDeclarations = structure.ScopeDeclarations
        };
    }

    private RuntimeActivityDescriptor StampBoundaryDescriptor(
        RuntimeActivityDescriptor descriptor,
        PlacementFrame frame,
        IReadOnlyList<PlacementBuild> children,
        IReadOnlyDictionary<string, string> placedNodeIds)
    {
        if (descriptor.Payload.ValueKind != JsonValueKind.Object)
            throw new InvalidOperationException($"Boundary descriptor '{descriptor.ConsumerKey}/{descriptor.SchemaVersion}' must contain an object payload.");
        var values = descriptor.Payload.EnumerateObject().ToDictionary(x => x.Name, x => x.Value.Clone(), StringComparer.Ordinal);
        values["definitionId"] = JsonSerializer.SerializeToElement(frame.Publication.DefinitionId);
        values["definitionVersionId"] = JsonSerializer.SerializeToElement(frame.Publication.DefinitionVersionId);
        values["version"] = JsonSerializer.SerializeToElement(frame.Publication.Version);
        values["templateHash"] = JsonSerializer.SerializeToElement(frame.Template.TemplateHash);
        values["sourceReferenceId"] = JsonSerializer.SerializeToElement(frame.SourceReference.SourceReferenceId);
        if (values.TryGetValue("entryNodeId", out var localEntry) && localEntry.ValueKind == JsonValueKind.String &&
            placedNodeIds.TryGetValue(localEntry.GetString() ?? string.Empty, out var placedEntryNodeId))
        {
            values["entryNodeId"] = JsonSerializer.SerializeToElement(placedEntryNodeId);
        }
        if (values.TryGetValue("entryOccurrenceId", out var entry) && entry.ValueKind == JsonValueKind.String)
        {
            var entryOccurrenceId = entry.GetString();
            var entryChild = children.SingleOrDefault(x => StringComparer.Ordinal.Equals(x.OccurrenceId, entryOccurrenceId));
            if (entryChild is not null)
                values["entryNodeId"] = JsonSerializer.SerializeToElement(entryChild.Root.ExecutableNodeId);
        }
        return new(descriptor.ConsumerKey, descriptor.SchemaVersion, JsonSerializer.SerializeToElement(values, Elsa.Serialization.Core.JsonBaseline.Options));
    }

    // #1007: resolves the authored node id the top-level boundary must adopt as its ExecutableNodeId when the
    // placement is nested inside a workflow container. Only the requested (top-level) frame qualifies — nested
    // occurrences keep their content-addressed ids — and only when the caller opts in and the invocation origin
    // carries the authoring node segment. Returns null to fall back to a generated content-addressed id.
    private static string? ResolveBoundaryRootAuthoredNodeId(PlacementFrame frame, ActivityTemplatePlacementRequest rootRequest)
    {
        if (!rootRequest.BindBoundaryRootToAuthoredNode || frame.OccurrenceId is not null)
            return null;

        var authoredNodeId = rootRequest.InvocationOrigin.Segments
            .LastOrDefault(segment => segment.Kind == ActivityInvocationOriginSegmentKind.AuthoredNode)?.Id;
        return string.IsNullOrWhiteSpace(authoredNodeId) ? null : authoredNodeId;
    }

    private string GenerateId(
        string prefix,
        ActivityInvocationOrigin origin,
        string localIdentity,
        ISet<string> generatedIds)
    {
        var identityOrigin = Extend(origin, new ActivityInvocationOriginSegment(ActivityInvocationOriginSegmentKind.NestedPlacement, localIdentity));
        var id = $"{prefix}-{placementHasher.ComputeHash(identityOrigin.ToCanonicalBytes())}";
        if (!generatedIds.Add(id))
            throw new InvalidOperationException($"Activity placement identity collision detected for '{id}'.");
        return id;
    }

    private static ActivityInvocationOrigin Extend(ActivityInvocationOrigin origin, params ActivityInvocationOriginSegment[] segments) =>
        new(origin.Segments.Concat(segments).ToArray());

    private static void ValidateExactBinding(
        ActivityDefinitionVersionPublication publication,
        ExecutableActivityTemplate template,
        WorkflowExecutableSourceReference reference,
        bool directSelection)
    {
        var lifecycleAllowed = directSelection
            ? publication.Lifecycle == Elsa.Activities.Design.Core.Models.ActivityDefinitionVersionLifecycle.Active
            : publication.Lifecycle is Elsa.Activities.Design.Core.Models.ActivityDefinitionVersionLifecycle.Active
                or Elsa.Activities.Design.Core.Models.ActivityDefinitionVersionLifecycle.Retired;
        if (!lifecycleAllowed ||
            !StringComparer.Ordinal.Equals(publication.TemplateId, template.TemplateId) ||
            !StringComparer.Ordinal.Equals(publication.TemplateHash, template.TemplateHash) ||
            !StringComparer.Ordinal.Equals(publication.SourceReferenceId, reference.SourceReferenceId) ||
            !StringComparer.Ordinal.Equals(reference.ArtifactId, template.TemplateId) ||
            !StringComparer.Ordinal.Equals(reference.DefinitionVersionId, publication.DefinitionVersionId))
            throw new InvalidOperationException($"Activity version '{publication.DefinitionVersionId}' does not match its exact template/Source Reference binding.");
    }

    private sealed class PlacementFrame(
        ActivityDefinitionVersionPublication publication,
        ExecutableActivityTemplate template,
        WorkflowExecutableSourceReference sourceReference,
        ActivityInvocationOrigin origin,
        string activityTypeKey,
        string? occurrenceId,
        string? parentOccurrenceId,
        string childSlotName,
        int childIndex,
        ExecutableActivityTemplateOccurrenceOverlay? occurrenceOverlay,
        bool inClosedScope = false,
        PlacementFrame? parent = null)
    {
        public ActivityDefinitionVersionPublication Publication { get; } = publication;
        public ExecutableActivityTemplate Template { get; } = template;
        public WorkflowExecutableSourceReference SourceReference { get; } = sourceReference;
        public ActivityInvocationOrigin Origin { get; } = origin;
        public string ActivityTypeKey { get; } = activityTypeKey;
        public string? OccurrenceId { get; } = occurrenceId;
        public string? ParentOccurrenceId { get; } = parentOccurrenceId;
        public string ChildSlotName { get; } = childSlotName;
        public int ChildIndex { get; } = childIndex;
        public ExecutableActivityTemplateOccurrenceOverlay? OccurrenceOverlay { get; } = occurrenceOverlay;
        /// <summary>This occurrence is a body node of a closed-scope graph.</summary>
        public bool InClosedScope { get; } = inClosedScope;
        /// <summary>The frame of the activity this occurrence is a step of; none for the placement's root.</summary>
        public PlacementFrame? Parent { get; } = parent;
        public ExecutableActivityTemplateDependency[] Dependencies { get; } = template.DirectDependencies
            .OrderBy(x => x.OccurrenceId, StringComparer.Ordinal)
            .ThenBy(x => x.DefinitionVersionId, StringComparer.Ordinal)
            .ToArray();
        public int NextDependencyIndex { get; set; }
        public List<PlacementBuild> Children { get; } = [];
    }

    private sealed record PlacementBuild(
        ExecutableNode Root,
        IReadOnlyDictionary<string, WorkflowExecutableResumeTarget> ResumeTargets,
        IReadOnlyList<ExecutableLayoutBoundarySegment> LayoutSegments,
        IReadOnlyCollection<Elsa.Activities.Runtime.Core.Models.RuntimeRequirement> RuntimeRequirements,
        ActivityInvocationOrigin Origin,
        string? OccurrenceId,
        string? ParentOccurrenceId,
        string ChildSlotName,
        int ChildIndex,
        ExecutableActivityTemplateOccurrenceOverlay? OccurrenceOverlay = null,
        IReadOnlyList<WorkflowExecutableActivityPresentationRecord>? Presentation = null)
    {
        public IReadOnlyList<WorkflowExecutableActivityPresentationRecord> ActivityPresentation => Presentation ?? [];
    }
}
