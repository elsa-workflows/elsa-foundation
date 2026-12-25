using System.Collections.ObjectModel;
using Elsa.Activities.Runtime.Core.Models;
using Elsa.Primitives.Models;
using System.Text.Json.Serialization;

namespace Elsa.Workflows.Runtime.Core.Models;

/// <summary>
/// A content-addressed, fully immutable workflow executable artifact: pure behavior, one row per
/// distinct behavior. Per-publish facts — scope, expiry, published/deleted timestamps, source provenance and the
/// layout sidecar — do NOT live here; they belong to the <see cref="WorkflowExecutableSourceReference"/> records
/// that point at this artifact.
/// </summary>
public sealed class WorkflowExecutable
{
    public WorkflowExecutable(
        WorkflowExecutableIdentity identity,
        ExecutableNode rootActivity,
        IReadOnlyDictionary<string, WorkflowExecutableResumeTarget> resumeTargets,
        DateTimeOffset createdAt,
        IReadOnlyDictionary<string, string> compatibilityMetadata,
        IncidentStrategyReference incidentStrategy)
        : this(
            identity,
            rootActivity,
            resumeTargets,
            createdAt,
            compatibilityMetadata,
            inputContract: null,
            dependencies: null,
            runtimeRequirements: null,
            storageDriverRequirements: null,
            incidentStrategy)
    {
    }

    public WorkflowExecutable(
        WorkflowExecutableIdentity identity,
        ExecutableNode rootActivity,
        IReadOnlyDictionary<string, WorkflowExecutableResumeTarget> resumeTargets,
        DateTimeOffset createdAt,
        IReadOnlyDictionary<string, string> compatibilityMetadata,
        IncidentStrategyReference incidentStrategy,
        IReadOnlyCollection<RuntimeRequirement>? runtimeRequirements = null,
        IReadOnlyCollection<RuntimeStorageDriverRequirement>? storageDriverRequirements = null)
        : this(
            identity,
            rootActivity,
            resumeTargets,
            createdAt,
            compatibilityMetadata,
            inputContract: null,
            dependencies: null,
            runtimeRequirements,
            storageDriverRequirements,
            incidentStrategy)
    {
    }

    public WorkflowExecutable(
        WorkflowExecutableIdentity identity,
        ExecutableNode rootActivity,
        IReadOnlyDictionary<string, WorkflowExecutableResumeTarget> resumeTargets,
        DateTimeOffset createdAt,
        IReadOnlyDictionary<string, string> compatibilityMetadata,
        WorkflowExecutableInputContract? inputContract,
        IReadOnlyCollection<WorkflowExecutableDependency>? dependencies,
        IncidentStrategyReference incidentStrategy)
        : this(
            identity,
            rootActivity,
            resumeTargets,
            createdAt,
            compatibilityMetadata,
            inputContract,
            dependencies,
            runtimeRequirements: null,
            storageDriverRequirements: null,
            incidentStrategy)
    {
    }

    public WorkflowExecutable(
        WorkflowExecutableIdentity identity,
        ExecutableNode rootActivity,
        IReadOnlyDictionary<string, WorkflowExecutableResumeTarget> resumeTargets,
        DateTimeOffset createdAt,
        IReadOnlyDictionary<string, string> compatibilityMetadata,
        WorkflowExecutableInputContract? inputContract,
        IReadOnlyCollection<WorkflowExecutableDependency>? dependencies,
        IReadOnlyCollection<RuntimeRequirement>? runtimeRequirements,
        IReadOnlyCollection<RuntimeStorageDriverRequirement>? storageDriverRequirements,
        IncidentStrategyReference incidentStrategy,
        PersistenceMode? persistenceMode = null,
        IReadOnlyCollection<RuntimeVariableDeclaration>? workflowVariables = null)
        : this(identity, rootActivity, resumeTargets, createdAt, compatibilityMetadata, inputContract,
            dependencies, runtimeRequirements, storageDriverRequirements, incidentStrategy, persistenceMode,
            workflowVariables, valuePolicies: null)
    {
    }

    [JsonConstructor]
    public WorkflowExecutable(
        WorkflowExecutableIdentity identity,
        ExecutableNode rootActivity,
        IReadOnlyDictionary<string, WorkflowExecutableResumeTarget> resumeTargets,
        DateTimeOffset createdAt,
        IReadOnlyDictionary<string, string> compatibilityMetadata,
        WorkflowExecutableInputContract? inputContract,
        IReadOnlyCollection<WorkflowExecutableDependency>? dependencies,
        IReadOnlyCollection<RuntimeRequirement>? runtimeRequirements,
        IReadOnlyCollection<RuntimeStorageDriverRequirement>? storageDriverRequirements,
        IncidentStrategyReference incidentStrategy,
        PersistenceMode? persistenceMode,
        IReadOnlyCollection<RuntimeVariableDeclaration>? workflowVariables,
        WorkflowValuePolicies? valuePolicies,
        IReadOnlyDictionary<string, string>? outputStorageDrivers = null,
        ValueRecordingPolicy? valueRecording = null)
    {
        ArgumentNullException.ThrowIfNull(identity);
        ArgumentNullException.ThrowIfNull(rootActivity);
        ArgumentNullException.ThrowIfNull(resumeTargets);
        ArgumentNullException.ThrowIfNull(compatibilityMetadata);
        ArgumentNullException.ThrowIfNull(incidentStrategy);

        var nodeSnapshot = rootActivity.DescendantsAndSelf().ToArray();

        Identity = identity;
        RootActivity = rootActivity;
        Nodes = Array.AsReadOnly(nodeSnapshot);
        NodesById = new ReadOnlyDictionary<string, ExecutableNode>(nodeSnapshot.ToDictionary(node => node.ExecutableNodeId, StringComparer.Ordinal));
        ResumeTargets = new ReadOnlyDictionary<string, WorkflowExecutableResumeTarget>(resumeTargets.ToDictionary(target => target.Key, target => target.Value, StringComparer.Ordinal));
        InputContract = inputContract;
        ValuePolicies = valuePolicies ?? WorkflowValuePolicies.Off;
        ValueRecording = valueRecording;
        Dependencies = SnapshotDependencies(dependencies, NodesById);
        PersistenceMode = persistenceMode;
        WorkflowVariables = SnapshotWorkflowVariables(workflowVariables);
        OutputStorageDrivers = outputStorageDrivers is { Count: > 0 }
            ? new ReadOnlyDictionary<string, string>(outputStorageDrivers.ToDictionary(item => item.Key, item => item.Value, StringComparer.Ordinal))
            : null;
        IncidentStrategy = incidentStrategy;
        CreatedAt = createdAt;
        CompatibilityMetadata = new ReadOnlyDictionary<string, string>(compatibilityMetadata.ToDictionary(item => item.Key, item => item.Value, StringComparer.Ordinal));
        RuntimeRequirements = Array.AsReadOnly((runtimeRequirements ?? [])
            .Concat(nodeSnapshot.Select(node => new RuntimeRequirement(
                node.Descriptor.ConsumerKey,
                node.Descriptor.SchemaVersion)))
            .Concat(RuntimeReadSelectionRequirement.For(nodeSnapshot, WorkflowVariables.Select(variable => variable.InitialBinding)))
            .Distinct()
            .OrderBy(item => item.ConsumerKey, StringComparer.Ordinal)
            .ThenBy(item => item.SchemaVersion, StringComparer.Ordinal)
            .ToArray());
        StorageDriverRequirements = Array.AsReadOnly((storageDriverRequirements ?? [])
            .Concat(DeclaredStorageDrivers.Of(nodeSnapshot))
            .Concat(WorkflowVariables.Select(variable => variable.StorageDriverKey)
                .Concat(InputContract?.Inputs.Select(input => input.StorageDriverKey) ?? [])
                .Concat(OutputStorageDrivers?.Values ?? [])
                .OfType<string>()
                .Select(key => new RuntimeStorageDriverRequirement(key)))
            .Distinct()
            .OrderBy(item => item.DriverKey, StringComparer.Ordinal)
            .ToArray());
    }

    public WorkflowExecutableIdentity Identity { get; }
    public ExecutableNode RootActivity { get; }
    public IReadOnlyCollection<ExecutableNode> Nodes { get; }
    public IReadOnlyDictionary<string, ExecutableNode> NodesById { get; }
    public IReadOnlyDictionary<string, WorkflowExecutableResumeTarget> ResumeTargets { get; }
    public WorkflowExecutableInputContract? InputContract { get; }
    public WorkflowValuePolicies ValuePolicies { get; }

    /// <summary>The workflow's choice to record the values of its runs, or <see langword="null"/> when it made none.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ValueRecordingPolicy? ValueRecording { get; }
    public IReadOnlyCollection<WorkflowExecutableDependency> Dependencies { get; }

    /// <summary>
    /// The persistence mode the workflow chose, compiled into this artifact, or <see langword="null"/> when it chose
    /// none and the host default applies. Part of the behavioral content hash: a mode change is a distinct executable
    /// identity, so it can never be silently aliased onto a same-graph artifact.
    /// </summary>
    public PersistenceMode? PersistenceMode { get; }

    /// <summary>
    /// The workflow-scope variable declarations compiled from the authored definition's
    /// <c>state.Variables</c>. These seed the canonical root variable frame (scope id
    /// <c>"workflow"</c>) at execution start; container-structure variables are NOT included here —
    /// each container node (including the root node) owns those under its own node-id scope.
    /// Part of the behavioral content hash: they define the workflow frame's key set and defaults.
    /// </summary>
    public IReadOnlyCollection<RuntimeVariableDeclaration> WorkflowVariables { get; }

    /// <summary>The storage driver of each workflow output that chose one, by output name; null when none did.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyDictionary<string, string>? OutputStorageDrivers { get; }

    /// <summary>
    /// The exact incident strategy selected at publication time. Runtime execution resolves this pinned reference
    /// without loading the authored workflow or consulting a mutable host default.
    /// </summary>
    public IncidentStrategyReference IncidentStrategy { get; }

    public DateTimeOffset CreatedAt { get; }
    public IReadOnlyDictionary<string, string> CompatibilityMetadata { get; }
    public IReadOnlyCollection<RuntimeRequirement> RuntimeRequirements { get; }
    public IReadOnlyCollection<RuntimeStorageDriverRequirement> StorageDriverRequirements { get; }

    private static IReadOnlyCollection<RuntimeVariableDeclaration> SnapshotWorkflowVariables(
        IReadOnlyCollection<RuntimeVariableDeclaration>? workflowVariables)
    {
        if (workflowVariables is null || workflowVariables.Count == 0)
            return Array.AsReadOnly(Array.Empty<RuntimeVariableDeclaration>());

        var snapshot = workflowVariables
            .Select(variable => variable ?? throw new ArgumentException("Workflow variable declarations cannot contain null entries.", nameof(workflowVariables)))
            .OrderBy(variable => variable.VariableKey, StringComparer.Ordinal)
            .ToArray();
        var duplicateKey = snapshot
            .GroupBy(variable => variable.VariableKey, StringComparer.Ordinal)
            .FirstOrDefault(group => group.Count() > 1)
            ?.Key;
        if (duplicateKey is not null)
            throw new ArgumentException($"The workflow variable declaration '{duplicateKey}' is duplicated.", nameof(workflowVariables));

        return Array.AsReadOnly(snapshot);
    }

    private static IReadOnlyCollection<WorkflowExecutableDependency> SnapshotDependencies(
        IReadOnlyCollection<WorkflowExecutableDependency>? dependencies,
        IReadOnlyDictionary<string, ExecutableNode> nodesById)
    {
        if (dependencies is null || dependencies.Count == 0)
            return Array.AsReadOnly(Array.Empty<WorkflowExecutableDependency>());

        var snapshot = dependencies
            .Select(dependency => dependency ?? throw new ArgumentException("Executable dependencies cannot contain null entries.", nameof(dependencies)))
            .OrderBy(dependency => dependency.ArtifactId, StringComparer.Ordinal)
            .ToArray();
        var duplicateArtifactId = snapshot
            .GroupBy(dependency => dependency.ArtifactId, StringComparer.Ordinal)
            .FirstOrDefault(group => group.Count() > 1)
            ?.Key;

        if (duplicateArtifactId is not null)
            throw new ArgumentException($"The direct executable dependency '{duplicateArtifactId}' is duplicated.", nameof(dependencies));

        foreach (var dependency in snapshot)
        {
            foreach (var nodeId in dependency.DispatchNodeIds)
            {
                if (!nodesById.ContainsKey(nodeId))
                    throw new ArgumentException($"Executable dependency '{dependency.ArtifactId}' binds unknown dispatch node '{nodeId}'.", nameof(dependencies));
            }
        }

        return Array.AsReadOnly(snapshot);
    }
}
