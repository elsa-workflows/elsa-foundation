using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;

namespace Elsa.Workflows.Engine.Serving;

internal sealed class EnginePersistenceModeResolver(PersistenceMode defaultMode) : IRuntimePersistenceModeResolver
{
    public PersistenceMode Default => defaultMode;

    // An activation strategy and a wait for a retry need recorded runs, so the default cannot make the runs of such a workflow Ephemeral.
    public PersistenceMode Resolve(WorkflowExecutable executable) => executable.PersistenceMode ??
        (defaultMode == PersistenceMode.Ephemeral && NeedsRecordedRuns(executable) ? PersistenceMode.Balanced : defaultMode);

    private static bool NeedsRecordedRuns(WorkflowExecutable executable) =>
        executable.ActivationStrategy is not null || executable.IncidentStrategy.Equals(IncidentStrategyBuiltIns.WaitForRetryReference);
}
