using Elsa.Primitives.Models;
using Elsa.Workflows.Runtime.Core.Models;

namespace Elsa.Workflows.Runtime.Core.Contracts;

/// <summary>
/// Computes the content-addressable identity of a compiled workflow executable: the deterministic
/// SHA-256 <c>ArtifactHash</c> over a canonical rendering of the executable, and the derived
/// <c>ArtifactId</c>.
/// </summary>
/// <remarks>
/// <para>
/// <b>The canonical payload shape is wire-significant</b>: any change here changes every artifact hash and id. It covers
/// behavior only and carries no source identity, so two executables with the same hash behave the same. The executable
/// store is create-only and finds executables by id, so an id must always come from this hash.
/// </para>
/// <para>
/// This is a <b>replacement contract</b>: exactly one hasher is meaningful per engine, and
/// two implementations would mean two definitions of identity.
/// </para>
/// </remarks>
public interface IWorkflowExecutableHasher
{
    /// <summary>Hashes the node tree alone.</summary>
    string ComputeHash(ExecutableNode rootActivity);

    /// <summary>Hashes the full behavioural payload — node tree, input contract, dependencies, persistence mode, variables and incident strategy.</summary>
    string ComputeHash(
        ExecutableNode rootActivity,
        WorkflowExecutableInputContract inputContract,
        IReadOnlyCollection<WorkflowExecutableDependency> dependencies,
        PersistenceMode? persistenceMode = null,
        IReadOnlyCollection<RuntimeVariableDeclaration>? workflowVariables = null,
        IncidentStrategyReference? incidentStrategy = null);

    /// <summary>Hashes the full behavioral payload including explicit pinned value policies, output storage drivers, the choice to record values and the activation strategy.</summary>
    string ComputeHash(
        ExecutableNode rootActivity,
        WorkflowExecutableInputContract inputContract,
        IReadOnlyCollection<WorkflowExecutableDependency> dependencies,
        PersistenceMode? persistenceMode,
        IReadOnlyCollection<RuntimeVariableDeclaration>? workflowVariables,
        IncidentStrategyReference? incidentStrategy,
        WorkflowValuePolicies valuePolicies,
        IReadOnlyDictionary<string, string>? outputStorageDrivers = null,
        ValueRecordingPolicy? valueRecording = null,
        string? activationStrategy = null);

    /// <summary>Derives the content-addressed artifact id from a computed hash.</summary>
    string CreateArtifactId(string artifactIdPrefix, string artifactHash);
}
