using Elsa.Workflows.Runtime.Core.Models;

namespace Elsa.Workflows.Runtime.Api.Services;

/// <summary>What the committed runs in the current tenant still need of the executables.</summary>
internal interface IWorkflowExecutableRetentionReader
{
    /// <summary>How many runs each executable has, by artifact id. An executable without runs is absent.</summary>
    ValueTask<IReadOnlyDictionary<string, int>> CountRunsAsync(CancellationToken cancellationToken);

    /// <summary>Whether a run was started from exactly this source reference.</summary>
    ValueTask<bool> IsPinnedAsync(WorkflowExecutableSourceReference source, CancellationToken cancellationToken);
}
