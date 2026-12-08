using System.Text.Json;
using System.Collections.Immutable;
using Elsa.Workflows.Design.Validations.Core.Contracts;
using Elsa.Workflows.Design.Validations.Core.Models;
using Elsa.Activities.Design.Persistence.Core.Entities;
using Elsa.Activities.Design.Persistence.Core.Stores;
using Elsa.Activities.Design.Core.Models;
using Elsa.Activities.Runtime.Core.Models;
using Elsa.Expressions.Core.Models;
using Elsa.Primitives.Models;
using Elsa.Workflows.Design.Core.Models;
using Elsa.Workflows.Design.Persistence.Core.Entities;
using Elsa.Workflows.Design.Persistence.Core.Stores;
using Elsa.Workflows.Publishing.Core.Contracts;
using Elsa.Workflows.Publishing.Core.Services;
using Elsa.Workflows.Publishing.Core.Models;
using Elsa.Workflows.Runtime.Core.Constants;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Services.Executables;

namespace Elsa.Workflows.Publishing.Services;

/// <summary>
/// Orchestrates workflow-executable compilation (#418): resolves the compile source, drives a single
/// authored-tree walk, and assembles the durable <see cref="WorkflowExecutable"/> artifact. Per-phase work is
/// delegated to focused collaborators — <see cref="ActivityTreeProjector"/> (walk + validate),
/// <see cref="ExecutableNodeCompiler"/> (node/resume-target compilation), and
/// <see cref="WorkflowExecutableHasher"/> (content-addressable identity).
/// </summary>
public sealed class WorkflowExecutableCompiler(
    IWorkflowDefinitionVersionStore workflowVersions,
    IActivityDefinitionVersionStore activityVersions,
    IActivityDefinitionVersionPublicationStore activityPublications,
    IExecutableActivityTemplateReader activityTemplates,
    IWorkflowExecutableSourceReferenceReader sourceReferences,
    ActivityTemplatePlacer templatePlacer,
    RuntimeInputBindingCompiler inputBindingCompiler,
    RuntimeOutputCaptureCompiler outputCaptureCompiler,
    WorkflowExecutableHasher hasher,
    ActivityTreeProjector activityTreeProjector,
    ExecutableNodeCompiler executableNodeCompiler,
    WorkflowExecutablePlacementSidecarContext? placementSidecars = null,
    IExecutableNodeMetadataEnricher? metadataEnricher = null,
    IWorkflowExecutableStore? executableStore = null,
    ActivityResultConversionPlanLinker? activityResultConversionPlanLinker = null,
    IIncidentStrategyCatalog? incidentStrategyCatalog = null)
    : IWorkflowExecutableCompiler
{
    private readonly IWorkflowExecutableStore? _executableStore = executableStore;

    private readonly IActivityDataSelectionAnalyzer? _dataSelectionAnalyzer;

    /// <summary>Uses the required scoped source authority while preserving every existing constructor signature.</summary>
    public WorkflowExecutableCompiler(
        IActivityDataSelectionAnalyzer dataSelectionAnalyzer,
        IWorkflowDefinitionVersionStore workflowVersions,
        IActivityDefinitionVersionStore activityVersions,
        IActivityDefinitionVersionPublicationStore activityPublications,
        IExecutableActivityTemplateReader activityTemplates,
        IWorkflowExecutableSourceReferenceReader sourceReferences,
        ActivityTemplatePlacer templatePlacer,
        RuntimeInputBindingCompiler inputBindingCompiler,
        RuntimeOutputCaptureCompiler outputCaptureCompiler,
        WorkflowExecutableHasher hasher,
        ActivityTreeProjector activityTreeProjector,
        ExecutableNodeCompiler executableNodeCompiler,
        WorkflowExecutablePlacementSidecarContext? placementSidecars = null,
        IExecutableNodeMetadataEnricher? metadataEnricher = null,
        IWorkflowExecutableStore? executableStore = null,
        ActivityResultConversionPlanLinker? activityResultConversionPlanLinker = null,
        IIncidentStrategyCatalog? incidentStrategyCatalog = null)
        : this(workflowVersions, activityVersions, activityPublications, activityTemplates, sourceReferences,
            templatePlacer, inputBindingCompiler, outputCaptureCompiler, hasher, activityTreeProjector,
            executableNodeCompiler, placementSidecars, metadataEnricher, executableStore,
            activityResultConversionPlanLinker, incidentStrategyCatalog)
    {
        _dataSelectionAnalyzer = dataSelectionAnalyzer ?? throw new ArgumentNullException(nameof(dataSelectionAnalyzer));
    }


    /// <summary>Preserves current main's pre-dependency-store primary-constructor signature.</summary>
    public WorkflowExecutableCompiler(
        IWorkflowDefinitionVersionStore workflowVersions,
        IActivityDefinitionVersionStore activityVersions,
        IActivityDefinitionVersionPublicationStore activityPublications,
        IExecutableActivityTemplateReader activityTemplates,
        IWorkflowExecutableSourceReferenceReader sourceReferences,
        ActivityTemplatePlacer templatePlacer,
        RuntimeInputBindingCompiler inputBindingCompiler,
        RuntimeOutputCaptureCompiler outputCaptureCompiler,
        WorkflowExecutableHasher hasher,
        ActivityTreeProjector activityTreeProjector,
        ExecutableNodeCompiler executableNodeCompiler,
        WorkflowExecutablePlacementSidecarContext? placementSidecars,
        IExecutableNodeMetadataEnricher? metadataEnricher)
        : this(
            workflowVersions,
            activityVersions,
            activityPublications,
            activityTemplates,
            sourceReferences,
            templatePlacer,
            inputBindingCompiler,
            outputCaptureCompiler,
            hasher,
            activityTreeProjector,
            executableNodeCompiler,
            placementSidecars,
            metadataEnricher,
            executableStore: null)
    {
    }

    public WorkflowExecutableCompiler(
        IWorkflowDefinitionVersionStore workflowVersions,
        IActivityDefinitionVersionStore activityVersions,
        IActivityDefinitionVersionPublicationStore activityPublications,
        IExecutableActivityTemplateReader activityTemplates,
        IWorkflowExecutableSourceReferenceReader sourceReferences,
        ActivityTemplatePlacer templatePlacer,
        RuntimeInputBindingCompiler inputBindingCompiler,
        RuntimeOutputCaptureCompiler outputCaptureCompiler,
        WorkflowExecutableHasher hasher,
        ActivityTreeProjector activityTreeProjector,
        ExecutableNodeCompiler executableNodeCompiler,
        WorkflowExecutablePlacementSidecarContext? placementSidecars)
        : this(
            workflowVersions,
            activityVersions,
            activityPublications,
            activityTemplates,
            sourceReferences,
            templatePlacer,
            inputBindingCompiler,
            outputCaptureCompiler,
            hasher,
            activityTreeProjector,
            executableNodeCompiler,
            placementSidecars,
            metadataEnricher: null)
    {
    }

    public async ValueTask<WorkflowExecutable> CompileAsync(
        WorkflowExecutableCompileRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        WorkflowExecutableCompileSource? source = null;
        try
        {
            source = request.Source ?? await GetVersionSourceAsync(request.VersionId, cancellationToken);
            var state = source.State;
            ArgumentNullException.ThrowIfNull(state);
            var valuePolicies = new WorkflowValuePolicies(
                state.StrategyOptions?.NullHandling?.DefaultOnNull ?? false,
                state.StrategyOptions?.NullHandling?.UndefinedAsNull ?? false);
            var policyBindingCompiler = inputBindingCompiler.WithValuePolicies(valuePolicies);
            var policyNodeCompiler = executableNodeCompiler.WithInputBindingCompiler(policyBindingCompiler);
            var policyTemplatePlacer = templatePlacer.WithInputBindingCompiler(policyBindingCompiler);

            foreach (var input in state.Inputs)
                ValidateWorkflowStorageDriver("input", input.Name, input.StorageDriverType);
            foreach (var output in state.Outputs)
                ValidateWorkflowStorageDriver("output", output.Name, output.StorageDriverType);

            var rootActivity = state.RootActivity
                ?? throw new ArgumentException(ActivityTreeProjector.NoRootActivityMessage);
            EnsureBuiltInStorageDrivers(state.Inputs, state.Outputs);

            var sourceAuthority = _dataSelectionAnalyzer
                ?? throw new InvalidOperationException("Workflow compilation requires the scoped activity data selection analyzer. Compose WorkflowDesignValidations and use the source-authority constructor.");

            // Single tree walk: children are projected once here and reused for both flattening and node
            // compilation, replacing the former double ProjectChildren traversal.
            var projection = activityTreeProjector.Project(rootActivity);
            policyNodeCompiler.SetConversionWarningSink(projection, request.Warnings);
            ActivityTreeProjector.Validate(projection.Nodes);
            policyNodeCompiler.ValidateIntrinsicVariableTargets(state, projection.Nodes);

            var activityRows = new Dictionary<string, ActivityDefinitionVersion>(StringComparer.Ordinal);
            var placedActivities = new Dictionary<string, ExecutableNode>(StringComparer.Ordinal);
            // One collection for every reusable call of this compile, so their shared input-read index is built once.
            var callWorkflowInputs = state.Inputs.ToArray();
            var placedResumeTargets = new Dictionary<string, WorkflowExecutableResumeTarget>(StringComparer.Ordinal);
            var placedNodeIds = new HashSet<string>(StringComparer.Ordinal);
            var placedStorageDriverRequirements = new HashSet<RuntimeStorageDriverRequirement>();
            var placedLayoutSegments = new List<ExecutableLayoutBoundarySegment>();
            var placedPresentation = new List<WorkflowExecutableActivityPresentationRecord>();
            var compiledBoundaryInputs = ImmutableDictionary.CreateBuilder<string, ImmutableArray<ArgumentState>>(StringComparer.Ordinal);
            foreach (var activity in projection.Nodes)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (activity.Intrinsic is not null)
                    continue;

                var publication = await activityPublications.FindAsync(activity.ActivityVersionId, cancellationToken);
                if (publication is null ||
                    publication.ResolveWorkflowResolutionKind() == ActivityDefinitionVersionResolutionKind.AuthorableActivity)
                {
                    if (!activityRows.ContainsKey(activity.ActivityVersionId))
                        activityRows[activity.ActivityVersionId] = await activityVersions.GetWithDefinitionAsync(activity.ActivityVersionId, cancellationToken);
                    continue;
                }

                if (projection.ChildProjections(activity).SelectMany(x => x.Activities).Any())
                    throw new ArgumentException($"Reusable activity node '{activity.NodeId}' cannot contain authored child activities; its structure is supplied by the exact published activity template.");

                var template = await activityTemplates.FindAsync(publication.TemplateId, cancellationToken)
                               ?? throw new ArgumentException($"Published activity version '{publication.DefinitionVersionId}' has no executable template '{publication.TemplateId}'.");
                placedStorageDriverRequirements.UnionWith(template.StorageDriverRequirements);
                var sourceReference = await sourceReferences.FindAsync(publication.SourceReferenceId, cancellationToken)
                                      ?? throw new ArgumentException($"Published activity version '{publication.DefinitionVersionId}' has no Source Reference '{publication.SourceReferenceId}'.");
                var bindings = policyNodeCompiler.PinPlacedBoundaryReads(
                    rootActivity,
                    projection,
                    state.Variables,
                    activity.NodeId,
                    CompileBoundaryInputs(activity, publication.Contract, template.Root.Descriptor, policyNodeCompiler.ConversionCompilerFor(template.Root.Descriptor, request.Warnings, activity.NodeId), callWorkflowInputs, out var effectiveInputs));
                compiledBoundaryInputs.Add(activity.NodeId, effectiveInputs);
                var outputCaptures = outputCaptureCompiler.CompileBoundaryOutputs(
                    activity.NodeId,
                    publication.Contract.Outputs,
                    activity.Outputs,
                    state.Variables);
                var origin = new ActivityInvocationOrigin([
                    new(ActivityInvocationOriginSegmentKind.WorkflowRoot, source.DefinitionVersionId),
                    new(ActivityInvocationOriginSegmentKind.AuthoredNode, activity.NodeId),
                    new(ActivityInvocationOriginSegmentKind.TemplateBoundary, publication.DefinitionVersionId)
                ]);
                // #1007: a reusable placed as a child inside a workflow container (Sequence, Flowchart, …) must
                // expose the authored node id as its boundary ExecutableNodeId, because the container's compiled
                // structure addresses that child by its authored node id. A reusable that is the workflow root is
                // addressed by nothing structural, so it keeps its content-addressed placement id.
                var isWorkflowRoot = StringComparer.Ordinal.Equals(activity.NodeId, rootActivity.NodeId);
                var placement = await policyTemplatePlacer.PlaceAsync(new(
                    publication,
                    template,
                    sourceReference,
                    origin,
                    publication.ActivityTypeKey,
                    bindings,
                    outputCaptures,
                    BindBoundaryRootToAuthoredNode: !isWorkflowRoot), cancellationToken);
                placedActivities.Add(activity.NodeId, placement.Root);
                placedLayoutSegments.AddRange(placement.LayoutSidecar.BoundarySegments);
                placedPresentation.AddRange(placement.ActivityPresentation);
                foreach (var nodeId in placement.Root.DescendantsAndSelf().Select(x => x.ExecutableNodeId))
                    placedNodeIds.Add(nodeId);
                foreach (var target in placement.ResumeTargets)
                {
                    if (!placedResumeTargets.TryAdd(target.Key, target.Value))
                        throw new ArgumentException($"Placed reusable activities produced duplicate resume target '{target.Key}'.");
                }
            }

            var compiledRoot = policyNodeCompiler.WithOutputDeclarations(state.Outputs).CompileRoot(rootActivity, projection, activityRows, placedActivities, state.Variables, state.Inputs);
            var sourceRevision = ExecutableActivityTemplateBehaviorHasher.ComputeCanonicalValueHash(new
            {
                source.SourceKind, source.SourceId, source.SourceVersion, source.DefinitionId,
                source.DefinitionVersionId, state
            });
            var sourceAnalysis = await sourceAuthority.AnalyzeAsync(new ActivityDataSelectionDocument(
                "Workflow", source.DefinitionId,
                sourceRevision,
                rootActivity, state.Inputs.ToImmutableArray(), state.Variables.ToImmutableArray(),
                state.Outputs.ToImmutableArray()) { CompiledBoundaryInputs = compiledBoundaryInputs.ToImmutable() }, cancellationToken: cancellationToken);
            if (!StringComparer.Ordinal.Equals(sourceAnalysis.ContractRevision, sourceRevision))
                throw new InvalidOperationException("Activity data selection analysis does not match the actual workflow candidate.");
            var sourceErrors = sourceAnalysis.Findings
                .Where(finding => StringComparer.Ordinal.Equals(finding.Severity, ValidationSeverities.Error))
                .ToImmutableArray();
            if (!sourceErrors.IsEmpty)
                throw new ActivityDataSelectionRejectedException(sourceErrors)
                {
                    ResourceKind = source.SourceKind,
                    ResourceId = source.SourceId
                };

            compiledRoot = MemberReadSelectionPinner.Pin(compiledRoot, sourceAnalysis.MemberReads);

            IReadOnlyCollection<ExecutableDependencyClaim> dependencyClaims = [];
            if (metadataEnricher is not null)
            {
                var enrichment = await metadataEnricher.EnrichCompilationAsync(request, source, compiledRoot, cancellationToken);
                compiledRoot = enrichment.RootActivity;
                dependencyClaims = enrichment.Dependencies;
            }

            ValidatePinnedActivityContracts(compiledRoot);

            try
            {
                ActivityTemplateDataSelectionGuard.Validate(compiledRoot, hasSourceAnalysis: true,
                    activityTreeProjector.DescribeDataSelectionFacts(compiledRoot, state));
            }
            catch (ActivityDataSelectionRejectedException refusal)
            {
                throw new ActivityDataSelectionRejectedException(refusal.Findings)
                {
                    ResourceKind = source.SourceKind,
                    ResourceId = source.SourceId
                };
            }

            // Direct result references can only be resolved once the complete executable tree (including
            // placed template boundaries and optional metadata enrichment) is available. Pin the producer
            // contract before computing the behavioral hash.
            compiledRoot = (activityResultConversionPlanLinker ?? new ActivityResultConversionPlanLinker(new ValueConversionPlanResolver()))
                .Link(compiledRoot);

            var inputContract = BuildInputContract(state.Inputs);
            var dependencies = BuildDependencies(dependencyClaims);
            var persistenceMode = CompilePersistenceMode(state.StrategyOptions);
            var workflowVariables = policyNodeCompiler.CompileWorkflowVariables(state.Variables);
            var incidentStrategy = ResolveIncidentStrategy(state.StrategyOptions, incidentStrategyCatalog);
            var artifactHash = hasher.ComputeHash(
                compiledRoot,
                inputContract,
                dependencies,
                persistenceMode,
                workflowVariables,
                incidentStrategy,
                valuePolicies);
            var artifactId = hasher.CreateArtifactId(request.ArtifactIdPrefix, artifactHash);
            await ValidateDependencyGraphAsync(artifactId, artifactHash, dependencies, cancellationToken);
            var metadata = (request.CompatibilityMetadata ?? new Dictionary<string, string>())
                .ToDictionary(item => item.Key, item => item.Value, StringComparer.Ordinal);

            var resumeTargets = policyNodeCompiler.BuildResumeTargets(compiledRoot, placedNodeIds).ToDictionary(x => x.Key, x => x.Value, StringComparer.Ordinal);
            foreach (var target in placedResumeTargets)
                if (!resumeTargets.TryAdd(target.Key, target.Value))
                    throw new ArgumentException($"Resume target '{target.Key}' collides with an ordinary workflow activity resume target.");

            var executableNodes = compiledRoot.DescendantsAndSelf().ToArray();
            var runtimeRequirements = executableNodes
                .Select(x => new RuntimeRequirement(x.Descriptor.ConsumerKey, x.Descriptor.SchemaVersion))
                .Distinct()
                .OrderBy(x => x.ConsumerKey, StringComparer.Ordinal)
                .ThenBy(x => x.SchemaVersion, StringComparer.Ordinal)
                .ToArray();
            var storageDriverRequirements = executableNodes
                .SelectMany(x => x.OutputCaptures.Values)
                .Select(x => new RuntimeStorageDriverRequirement(x.StorageDriverKey))
                .Concat(placedStorageDriverRequirements)
                .Distinct()
                .OrderBy(x => x.DriverKey, StringComparer.Ordinal)
                .ToArray();

            var executable = new WorkflowExecutable(
                identity: new WorkflowExecutableIdentity(
                    ArtifactId: artifactId,
                    DefinitionId: source.DefinitionId,
                    DefinitionVersionId: source.DefinitionVersionId,
                    ArtifactVersion: source.ArtifactVersion,
                    ArtifactHash: artifactHash),
                rootActivity: compiledRoot,
                resumeTargets: resumeTargets,
                createdAt: request.CreatedAt,
                compatibilityMetadata: metadata,
                runtimeRequirements: runtimeRequirements,
                storageDriverRequirements: storageDriverRequirements,
                inputContract: inputContract,
                dependencies: dependencies,
                persistenceMode: persistenceMode,
                workflowVariables: workflowVariables,
                incidentStrategy: incidentStrategy,
                valuePolicies: valuePolicies);
            placementSidecars?.Set(source.DefinitionVersionId, placedLayoutSegments);
            placementSidecars?.SetPresentation(source.DefinitionVersionId, placedPresentation);
            return executable;
        }
        catch (Exception exception) when (
            exception is not WorkflowExecutableCompilationException &&
            (exception is WorkflowExecutableDependencyGraphException or ActivityDataSelectionRejectedException or ArgumentException or InvalidOperationException))
        {
            throw new WorkflowExecutableCompilationException(source?.DefinitionId, source?.DefinitionVersionId, exception.Message, exception);
        }
    }

    private static void ValidateWorkflowStorageDriver(string kind, string name, string? driver)
    {
        if (!string.IsNullOrWhiteSpace(driver) &&
            !StringComparer.Ordinal.Equals(driver, WellKnownRuntimeDurableValueStorageDrivers.Json))
            throw new ArgumentException(
                $"Workflow {kind} '{name}' selects storage driver '{driver}', but storage drivers other than '{WellKnownRuntimeDurableValueStorageDrivers.Json}' are not supported for workflow {kind}s yet.");
    }

    private static IReadOnlyDictionary<string, RuntimeInputBinding> CompileBoundaryInputs(
        Elsa.Workflows.Design.Core.Models.ActivityNode activity,
        Elsa.Activities.Design.Core.Models.ActivityContract contract,
        RuntimeActivityDescriptor boundaryDescriptor,
        RuntimeInputBindingCompiler compiler,
        IReadOnlyCollection<InputDefinition> workflowInputs,
        out ImmutableArray<ArgumentState> effectiveInputs)
    {
        var definitions = contract.Inputs.ToDictionary(x => x.ReferenceKey, StringComparer.Ordinal);
        // Like any workflow node, a call reads the workflow's own inputs from its request, keyed by input name.
        var authored = ExecutableNodeCompiler.LowerWorkflowInputReads(activity.Inputs.ToArray(), workflowInputs);
        var duplicate = authored.GroupBy(x => x.ReferenceKey, StringComparer.Ordinal).FirstOrDefault(x => x.Count() > 1);
        if (duplicate is not null)
            throw new ArgumentException($"Activity node '{activity.NodeId}' declares input '{duplicate.Key}' more than once.");
        foreach (var input in authored)
            if (!definitions.ContainsKey(input.ReferenceKey))
                throw new ArgumentException($"Activity node '{activity.NodeId}' input '{input.ReferenceKey}' does not match the published activity contract.");

        var authoredByKey = authored.ToDictionary(x => x.ReferenceKey, StringComparer.Ordinal);
        var inputStates = new List<(Elsa.Activities.Design.Core.Models.ActivityInputContract Input, ArgumentState? State)>();
        foreach (var input in contract.Inputs.OrderBy(x => x.ReferenceKey, StringComparer.Ordinal))
        {
            ArgumentState? inputState = authoredByKey.TryGetValue(input.ReferenceKey, out var state)
                ? state
                : input.Default is not null
                    ? new(input.ReferenceKey, ArgumentValue.FromClr(input.Default.Value, input.Default.Syntax), null, null, null, null)
                    : null;
            if (inputState is null)
            {
                if (input.IsRequired)
                    throw new ArgumentException($"Activity node '{activity.NodeId}' is missing required input '{input.ReferenceKey}'.");
            }

            inputStates.Add((input, inputState));
        }

        // A reusable boundary is activated by its template root, which for a graph template captures its inputs
        // outside CLR activation; the check covers contract defaults as well as authored inputs, and runs once for the
        // whole node before any input is compiled.
        compiler.EnsureSecretBindingsAdmissible(
            activity.NodeId,
            boundaryDescriptor,
            inputStates.Where(x => x.State is not null).Select(x => x.State!));
        var result = new Dictionary<string, RuntimeInputBinding>(StringComparer.OrdinalIgnoreCase);
        foreach (var (input, inputState) in inputStates)
            result[input.ReferenceKey] = inputState is null
                ? compiler.CompileUnboundPublishedBoundaryInput(activity.NodeId, input)
                : compiler.CompilePublishedBoundaryInput(activity.NodeId, input, inputState);
        effectiveInputs = [.. inputStates.Where(item => item.State is not null).Select(item => item.State!)];
        return result;
    }

    /// <summary>
    /// Fail-fast mirror of the runtime VF-ACT-001 dispatch check: a CLR activity node that reaches the
    /// runtime without a pinned contract poisons its scheduler work item, so publication refuses the
    /// artifact instead. The gate runs on the final tree — after node compilation, template placement,
    /// and metadata enrichment — so a contract dropped by any of those rebuilds is caught here.
    /// </summary>
    private static void ValidatePinnedActivityContracts(ExecutableNode root)
    {
        foreach (var node in root.DescendantsAndSelf())
        {
            if (node.IntrinsicKind is not null ||
                node.ActivityContract is not null ||
                !StringComparer.Ordinal.Equals(node.Descriptor.ConsumerKey, WellKnownRuntimeActivityConsumers.ClrActivity))
                continue;

            string? typeAlias = null;
            try
            {
                typeAlias = node.Descriptor.Payload
                    .Deserialize<ClrActivityDescriptor>(DescriptorPayloadSerializer.Options)?
                    .TypeAlias;
            }
            catch (JsonException)
            {
                // A malformed descriptor payload still fails the gate; the alias is just unavailable for the message.
            }

            throw new ArgumentException(
                $"VF-ACT-001: Executable CLR activity node '{node.ExecutableNodeId}' (activity type '{node.ActivityType}', type alias '{typeAlias ?? "<unknown>"}') compiled without a pinned activity contract. " +
                "The type alias must resolve to a registered CLR activity type that declares a typed result; publication is refused instead of deferring the failure to runtime dispatch.");
        }
    }

    private async ValueTask ValidateDependencyGraphAsync(
        string candidateArtifactId,
        string candidateArtifactHash,
        IReadOnlyCollection<WorkflowExecutableDependency> dependencies,
        CancellationToken cancellationToken)
    {
        if (dependencies.Count == 0 || _executableStore is null)
            return;

        if (_executableStore.SupportsModelMaterial)
        {
            var materials = new List<RuntimeExecutionMaterial>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            string? continuation = null;
            do
            {
                var page = await _executableStore.ListMaterialPageAsync(new(RuntimeStorePageRequest.MaximumLimit, continuation), cancellationToken);
                materials.AddRange(page.Items); continuation = page.NextContinuationToken;
                if (continuation is not null && !seen.Add(continuation)) throw new InvalidDataException("The runtime material provider repeated its dependency page.");
            } while (continuation is not null);
            var materialRoots = dependencies.Select(dependency => materials.FirstOrDefault(material => material.Identity.ArtifactId == dependency.ArtifactId)?.Identity
                ?? new WorkflowExecutableIdentity(dependency.ArtifactId, string.Empty, string.Empty, string.Empty, dependency.ArtifactHash)).ToArray();
            foreach (var dependency in dependencies)
                if (materialRoots.First(root => root.ArtifactId == dependency.ArtifactId).ArtifactHash != dependency.ArtifactHash)
                    throw new ArgumentException($"Dependency '{dependency.ArtifactId}' differs from its compiled hash.");
            var materialClosure = WorkflowExecutableDependencyGraph.ResolveMaterialClosure(materialRoots, materials);
            if (materialClosure.Any(material => material.Identity.ArtifactId == candidateArtifactId && material.Identity.ArtifactHash == candidateArtifactHash))
                throw new ArgumentException($"Candidate executable recurs in its dependency closure: {candidateArtifactId}@{candidateArtifactHash}.", nameof(dependencies));
            return;
        }

        var storedExecutables = await _executableStore.ListAllAsync(cancellationToken);
        var roots = dependencies
            .Select(dependency => new WorkflowExecutableIdentity(
                dependency.ArtifactId,
                DefinitionId: string.Empty,
                DefinitionVersionId: string.Empty,
                ArtifactVersion: string.Empty,
                dependency.ArtifactHash))
            .ToArray();
        var closure = WorkflowExecutableDependencyGraph.ResolveClosure(roots, storedExecutables);
        var recurrencePath = FindDependencyPath(roots, closure, candidateArtifactId, candidateArtifactHash);
        if (recurrencePath is not null)
        {
            var renderedPath = string.Join(
                " -> ",
                recurrencePath.Select(identity => $"{identity.ArtifactId}@{identity.ArtifactHash}"));
            throw new ArgumentException(
                $"Candidate executable recurs in its dependency closure: {candidateArtifactId}@{candidateArtifactHash} -> {renderedPath}.",
                nameof(dependencies));
        }
    }

    private static IReadOnlyCollection<WorkflowExecutableIdentity>? FindDependencyPath(
        IReadOnlyCollection<WorkflowExecutableIdentity> roots,
        IReadOnlyCollection<WorkflowExecutable> closure,
        string targetArtifactId,
        string targetArtifactHash)
    {
        var byArtifactId = closure.ToDictionary(executable => executable.Identity.ArtifactId, StringComparer.Ordinal);
        var visited = new HashSet<(string ArtifactId, string ArtifactHash)>();
        var path = new List<WorkflowExecutableIdentity>();
        foreach (var root in roots
                     .OrderBy(identity => identity.ArtifactId, StringComparer.Ordinal)
                     .ThenBy(identity => identity.ArtifactHash, StringComparer.Ordinal))
        {
            if (Visit(root))
                return Array.AsReadOnly(path.ToArray());
        }

        return null;

        bool Visit(WorkflowExecutableIdentity expected)
        {
            if (!visited.Add((expected.ArtifactId, expected.ArtifactHash)))
                return false;

            var executable = byArtifactId[expected.ArtifactId];
            path.Add(executable.Identity);
            if (StringComparer.Ordinal.Equals(executable.Identity.ArtifactId, targetArtifactId) &&
                StringComparer.Ordinal.Equals(executable.Identity.ArtifactHash, targetArtifactHash))
            {
                return true;
            }

            foreach (var dependency in executable.Dependencies
                         .OrderBy(item => item.ArtifactId, StringComparer.Ordinal)
                         .ThenBy(item => item.ArtifactHash, StringComparer.Ordinal))
            {
                if (Visit(new WorkflowExecutableIdentity(
                        dependency.ArtifactId,
                        DefinitionId: string.Empty,
                        DefinitionVersionId: string.Empty,
                        ArtifactVersion: string.Empty,
                        dependency.ArtifactHash)))
                {
                    return true;
                }
            }

            path.RemoveAt(path.Count - 1);
            return false;
        }
    }

    // Compile the workflow's chosen persistence mode into the executable. The authored value is a mode name, matched
    // exactly so a typo or a numeric string fails here at publish instead of running under a mode nobody chose. No
    // choice compiles to null: the host default applies and the artifact hash is the same as for an executable compiled
    // before the field existed.
    private static PersistenceMode? CompilePersistenceMode(WorkflowStrategyOptions? strategyOptions)
    {
        var authored = strategyOptions?.PersistenceMode;
        if (string.IsNullOrWhiteSpace(authored))
            return null;

        var names = Enum.GetNames<PersistenceMode>();
        if (names.Contains(authored, StringComparer.Ordinal))
            return Enum.Parse<PersistenceMode>(authored);

        throw new ArgumentException(
            $"Persistence mode '{authored}' is not recognized. Use one of: {string.Join(", ", names.Select(name => $"'{name}'"))}.");
    }

    private static IncidentStrategyReference ResolveIncidentStrategy(
        WorkflowStrategyOptions? strategyOptions,
        IIncidentStrategyCatalog? catalog)
    {
        var authored = strategyOptions?.IncidentStrategy;

        // Compatibility constructors used by existing direct compiler tests predate the catalog. Production
        // composition registers the catalog, whose DefaultStrategy already implements the Fault/1 fallback.
        if (catalog is null)
        {
            if (authored is not null)
                throw new ArgumentException(
                    $"Authored incident strategy '{authored}' cannot be resolved because no {nameof(IIncidentStrategyCatalog)} is configured.");

            return IncidentStrategyBuiltIns.FaultReference;
        }

        var requested = authored ?? catalog.DefaultStrategy;
        if (!catalog.TryGet(requested, out var descriptor))
            throw new ArgumentException($"Incident strategy '{requested}' is not registered.");

        // Pin the descriptor identity so case-insensitive alias lookup cannot leak a non-canonical authored spelling
        // into an executable's durable behavior or identity hash.
        return descriptor.Reference;
    }

    // A workflow's own inputs and outputs are seeded and written inline; no other storage driver is implemented for
    // them yet (#5698). Refuse the choice instead of storing the value inline against it.
    private static void EnsureBuiltInStorageDrivers(IEnumerable<InputDefinition> inputs, IEnumerable<OutputDefinition> outputs)
    {
        foreach (var input in inputs)
            if (!UnsupportedStorageDriverDiagnostics.IsBuiltIn(input.StorageDriverType))
                throw UnsupportedStorageDriverDiagnostics.WorkflowInput(input.Name, input.StorageDriverType!);
        foreach (var output in outputs)
            if (!UnsupportedStorageDriverDiagnostics.IsBuiltIn(output.StorageDriverType))
                throw UnsupportedStorageDriverDiagnostics.WorkflowOutput(output.Name, output.StorageDriverType!);
    }

    private WorkflowExecutableInputContract BuildInputContract(IEnumerable<InputDefinition> inputs)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        var declarations = inputs.Select(input =>
        {
            ArgumentNullException.ThrowIfNull(input);
            if (!string.IsNullOrWhiteSpace(input.DefaultSyntax) &&
                !StringComparer.Ordinal.Equals(input.DefaultSyntax, "Literal"))
            {
                throw new ArgumentException(
                    $"Workflow input '{input.Name}' uses unsupported default syntax '{input.DefaultSyntax}'. Only literal defaults can be compiled.");
            }

            if (input.IsRequired && input.DefaultValue.HasValue)
                throw new ArgumentException($"VF-ACT-014: Workflow input '{input.Name}' has a default but Required is on; set Required off.");
            var isNullable = inputBindingCompiler.AuthoredAllowsNull(input.Type);
            if (!input.IsRequired && !input.DefaultValue.HasValue && !isNullable &&
                !inputBindingCompiler.TryAuthoredDefault(input.Type, out _))
                throw new ArgumentException($"VF-ACT-003: Optional workflow input '{input.Name}' requires Required on or a declared default through the API or JSON.");
            return new WorkflowDeclaredInput(input.Name, input.Type, input.IsRequired, input.DefaultValue, isNullable);
        }).ToArray();

        return new WorkflowExecutableInputContract(WorkflowExecutableInputContract.CurrentVersion, declarations);
    }

    private static IReadOnlyCollection<WorkflowExecutableDependency> BuildDependencies(
        IReadOnlyCollection<ExecutableDependencyClaim> claims)
    {
        ArgumentNullException.ThrowIfNull(claims);
        var snapshot = claims.ToArray();
        foreach (var claim in snapshot)
        {
            ArgumentNullException.ThrowIfNull(claim);
            ArgumentException.ThrowIfNullOrWhiteSpace(claim.ExecutableNodeId);
            ArgumentException.ThrowIfNullOrWhiteSpace(claim.ArtifactId);
            ArgumentException.ThrowIfNullOrWhiteSpace(claim.ArtifactHash);
        }

        var conflictingNode = snapshot
            .GroupBy(claim => claim.ExecutableNodeId, StringComparer.Ordinal)
            .FirstOrDefault(group => group
                .Select(claim => (claim.ArtifactId, claim.ArtifactHash))
                .Distinct()
                .Skip(1)
                .Any());
        if (conflictingNode is not null)
            throw new ArgumentException($"Executable node '{conflictingNode.Key}' has conflicting dependency claims.");

        var dependencies = new List<WorkflowExecutableDependency>();
        foreach (var artifactGroup in snapshot
                     .GroupBy(claim => claim.ArtifactId, StringComparer.Ordinal)
                     .OrderBy(group => group.Key, StringComparer.Ordinal))
        {
            var hashes = artifactGroup.Select(claim => claim.ArtifactHash).Distinct(StringComparer.Ordinal).ToArray();
            if (hashes.Length != 1)
                throw new ArgumentException($"Executable dependency artifact '{artifactGroup.Key}' has conflicting hashes.");

            dependencies.Add(new WorkflowExecutableDependency(
                artifactGroup.Key,
                hashes[0],
                artifactGroup.Select(claim => claim.ExecutableNodeId).ToArray()));
        }

        return Array.AsReadOnly(dependencies.ToArray());
    }

    private async Task<WorkflowExecutableCompileSource> GetVersionSourceAsync(
        string versionId,
        CancellationToken cancellationToken)
    {
        var version = await workflowVersions.GetWithDefinitionAsync(versionId, cancellationToken);
        return new WorkflowExecutableCompileSource(
            DefinitionId: version.DefinitionId,
            DefinitionVersionId: version.Id,
            ArtifactVersion: version.Version,
            State: version.State,
            SourceKind: "WorkflowDefinitionVersion",
            SourceId: version.Id,
            SourceVersion: version.Version);
    }
}
