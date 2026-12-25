using Elsa.Workflows.Runtime.Core.Models;

namespace Elsa.Workflows.Runtime.Core.Contracts;

/// <summary>Resolves the persistence mode of a workflow's runs: the mode the workflow chose, over the host's default.</summary>
/// <remarks>This is a <b>replacement contract</b>. The runtime registers its own with <c>TryAdd</c>, so a host registers another first or replaces it.</remarks>
public interface IRuntimePersistenceModeResolver
{
    /// <summary>The mode of a workflow that chose none.</summary>
    PersistenceMode Default { get; }

    PersistenceMode Resolve(WorkflowExecutable executable);
}
