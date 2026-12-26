using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;

namespace Elsa.Workflows.Runtime.Services.Executables;

/// <summary>
/// Loads and validates the immutable transitive dependency closure of one or more executable artifacts.
/// </summary>
public sealed class WorkflowExecutableDependencyGraph(IWorkflowExecutableStore executableStore)
{
    /// <summary>Loads and resolves the closure rooted at <paramref name="root"/>.</summary>
    public async ValueTask<IReadOnlyCollection<WorkflowExecutable>> LoadClosureAsync(
        WorkflowExecutableIdentity root,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(root);
        return ResolveClosure([root], await LoadExecutablesAsync([root.ArtifactId], cancellationToken));
    }

    internal async ValueTask<IReadOnlyCollection<RuntimeExecutionMaterial>> LoadMaterialClosureAsync(
        WorkflowExecutableIdentity root, CancellationToken cancellationToken)
    {
        if (!executableStore.SupportsModelMaterial)
            throw new NotSupportedException("The executable provider cannot expose physical model material.");
        return ResolveMaterialClosure([root], await LoadMaterialsAsync([root.ArtifactId], cancellationToken));
    }

    /// <summary>Loads the stored executables among <paramref name="artifactIds"/> and everything they depend on.</summary>
    public ValueTask<IReadOnlyCollection<WorkflowExecutable>> LoadExecutablesAsync(
        IEnumerable<string> artifactIds, CancellationToken cancellationToken = default) =>
        LoadReachableAsync(artifactIds, executableStore.FindAsync,
            executable => executable.Dependencies.Select(dependency => dependency.ArtifactId), cancellationToken);

    /// <summary>Loads the stored materials among <paramref name="artifactIds"/> and everything they depend on.</summary>
    public ValueTask<IReadOnlyCollection<RuntimeExecutionMaterial>> LoadMaterialsAsync(
        IEnumerable<string> artifactIds, CancellationToken cancellationToken = default) =>
        LoadReachableAsync(artifactIds, executableStore.FindMaterialAsync,
            material => material.NativeWorkflow is { } native
                ? native.Dependencies.Select(dependency => dependency.ArtifactId)
                : material.Model!.Dependencies.Select(dependency => dependency.Executable.ArtifactId), cancellationToken);

    // Follows the dependencies instead of listing the store: every start needs a closure, and listing would make each
    // start read all published workflows. A missing artifact is left for the resolver to report.
    private static async ValueTask<IReadOnlyCollection<T>> LoadReachableAsync<T>(
        IEnumerable<string> artifactIds,
        Func<string, CancellationToken, ValueTask<T?>> find,
        Func<T, IEnumerable<string>> dependenciesOf,
        CancellationToken cancellationToken) where T : class
    {
        var loaded = new List<T>();
        var pending = new Queue<string>(artifactIds);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        while (pending.TryDequeue(out var artifactId))
        {
            if (!seen.Add(artifactId) || await find(artifactId, cancellationToken) is not { } item)
                continue;
            loaded.Add(item);
            foreach (var dependency in dependenciesOf(item))
                pending.Enqueue(dependency);
        }
        return loaded;
    }

    /// <summary>Validates an artifact dependency closure over actual native/model material snapshots.</summary>
    public static IReadOnlyCollection<RuntimeExecutionMaterial> ResolveMaterialClosure(
        IReadOnlyCollection<WorkflowExecutableIdentity> roots, IReadOnlyCollection<RuntimeExecutionMaterial> materials)
    {
        var byId = new Dictionary<string, RuntimeExecutionMaterial>(StringComparer.Ordinal);
        foreach (var material in materials)
            if (!byId.TryAdd(material.Identity.ArtifactId, material))
                throw NewFailure(WorkflowExecutableDependencyGraphFailureKind.ConflictingIdentity, "The material snapshot repeats an artifact ID.");
        var resolved = new Dictionary<string, RuntimeExecutionMaterial>(StringComparer.Ordinal);
        var active = new HashSet<string>(StringComparer.Ordinal);
        foreach (var root in roots.OrderBy(x => x.ArtifactId, StringComparer.Ordinal))
            Visit(root.ArtifactId, root.ArtifactHash, byId.TryGetValue(root.ArtifactId, out var value) && value.Model is not null ? root : null);
        return resolved.Values.OrderBy(x => x.Identity.ArtifactId, StringComparer.Ordinal).ToArray();

        void Visit(string id, string hash, WorkflowExecutableIdentity? fullPin)
        {
            if (!byId.TryGetValue(id, out var material))
                throw NewFailure(WorkflowExecutableDependencyGraphFailureKind.MissingArtifact, $"Runtime material '{id}' is missing.");
            if (material.Identity.ArtifactHash != hash)
                throw NewFailure(WorkflowExecutableDependencyGraphFailureKind.HashMismatch, $"Runtime material '{id}' does not match its dependency hash.");
            if (fullPin is not null && !WorkflowExecutableIdentityComparer.MatchesPinnedSnapshot(material.Identity, fullPin))
                throw NewFailure(WorkflowExecutableDependencyGraphFailureKind.ConflictingIdentity, $"Runtime material '{id}' does not match its complete dependency pin.");
            if (active.Contains(id)) throw NewFailure(WorkflowExecutableDependencyGraphFailureKind.Cycle, $"Runtime material dependency cycle at '{id}'.");
            if (resolved.ContainsKey(id)) return;
            active.Add(id);
            if (material.NativeWorkflow is { } native)
                foreach (var edge in native.Dependencies) Visit(edge.ArtifactId, edge.ArtifactHash, null);
            else
                foreach (var edge in material.Model!.Dependencies) Visit(edge.Executable.ArtifactId, edge.Executable.ArtifactHash, edge.Executable);
            active.Remove(id);
            resolved.Add(id, material);
        }
    }

    /// <summary>
    /// Resolves a deterministic, de-duplicated closure from a caller-owned store snapshot. Every edge is checked
    /// against the child's full artifact ID/hash identity. Missing artifacts, hash mismatches, conflicting identities,
    /// and exact-identity cycles fail closed.
    /// </summary>
    public static IReadOnlyCollection<WorkflowExecutable> ResolveClosure(
        IReadOnlyCollection<WorkflowExecutableIdentity> roots,
        IReadOnlyCollection<WorkflowExecutable> executables)
    {
        ArgumentNullException.ThrowIfNull(roots);
        ArgumentNullException.ThrowIfNull(executables);

        var byArtifactId = new Dictionary<string, WorkflowExecutable>(StringComparer.Ordinal);
        foreach (var executable in executables)
        {
            ArgumentNullException.ThrowIfNull(executable);
            var artifactId = executable.Identity.ArtifactId;
            if (!byArtifactId.TryAdd(artifactId, executable))
            {
                throw NewFailure(
                    WorkflowExecutableDependencyGraphFailureKind.ConflictingIdentity,
                    $"The executable store snapshot contains more than one artifact with ID '{artifactId}'.");
            }
        }

        var resolved = new Dictionary<ArtifactIdentity, WorkflowExecutable>();
        var active = new HashSet<ArtifactIdentity>();
        var path = new List<ArtifactIdentity>();
        foreach (var root in roots
                     .OrderBy(root => root.ArtifactId, StringComparer.Ordinal)
                     .ThenBy(root => root.ArtifactHash, StringComparer.Ordinal))
        {
            Visit(new ArtifactIdentity(root.ArtifactId, root.ArtifactHash));
        }

        return Array.AsReadOnly(resolved
            .OrderBy(item => item.Key.ArtifactId, StringComparer.Ordinal)
            .ThenBy(item => item.Key.ArtifactHash, StringComparer.Ordinal)
            .Select(item => item.Value)
            .ToArray());

        void Visit(ArtifactIdentity expected)
        {
            if (active.Contains(expected))
            {
                var cycleStart = path.FindIndex(item => item == expected);
                var cycle = path.Skip(Math.Max(0, cycleStart)).Append(expected);
                throw NewFailure(
                    WorkflowExecutableDependencyGraphFailureKind.Cycle,
                    $"The executable dependency graph contains an exact artifact cycle: {RenderPath(cycle)}.");
            }

            if (resolved.ContainsKey(expected))
                return;

            if (!byArtifactId.TryGetValue(expected.ArtifactId, out var executable))
            {
                throw NewFailure(
                    WorkflowExecutableDependencyGraphFailureKind.MissingArtifact,
                    $"Executable dependency '{expected.ArtifactId}@{expected.ArtifactHash}' is missing. Path: {RenderPath(path.Append(expected))}.");
            }

            if (!StringComparer.Ordinal.Equals(executable.Identity.ArtifactId, expected.ArtifactId) ||
                !StringComparer.Ordinal.Equals(executable.Identity.ArtifactHash, expected.ArtifactHash))
            {
                throw NewFailure(
                    WorkflowExecutableDependencyGraphFailureKind.HashMismatch,
                    $"Executable dependency '{expected.ArtifactId}' expected hash '{expected.ArtifactHash}' but stored hash was '{executable.Identity.ArtifactHash}'. Path: {RenderPath(path.Append(expected))}.");
            }

            active.Add(expected);
            path.Add(expected);
            try
            {
                foreach (var dependency in executable.Dependencies
                             .OrderBy(dependency => dependency.ArtifactId, StringComparer.Ordinal)
                             .ThenBy(dependency => dependency.ArtifactHash, StringComparer.Ordinal))
                {
                    Visit(new ArtifactIdentity(dependency.ArtifactId, dependency.ArtifactHash));
                }

                resolved.Add(expected, executable);
            }
            finally
            {
                path.RemoveAt(path.Count - 1);
                active.Remove(expected);
            }
        }
    }

    private static WorkflowExecutableDependencyGraphException NewFailure(
        WorkflowExecutableDependencyGraphFailureKind kind,
        string message) =>
        new(kind, message);

    private static string RenderPath(IEnumerable<ArtifactIdentity> path) =>
        string.Join(" -> ", path.Select(item => $"{item.ArtifactId}@{item.ArtifactHash}"));

    private readonly record struct ArtifactIdentity(string ArtifactId, string ArtifactHash);
}

/// <summary>Classifies a fail-closed executable dependency graph integrity failure.</summary>
public enum WorkflowExecutableDependencyGraphFailureKind
{
    MissingArtifact,
    HashMismatch,
    ConflictingIdentity,
    Cycle
}

/// <summary>Raised when an executable dependency closure cannot be trusted.</summary>
public sealed class WorkflowExecutableDependencyGraphException(
    WorkflowExecutableDependencyGraphFailureKind kind,
    string message) : InvalidOperationException(message)
{
    public WorkflowExecutableDependencyGraphFailureKind Kind { get; } = kind;
}
