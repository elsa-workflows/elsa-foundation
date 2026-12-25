using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;

namespace Elsa.Workflows.Runtime.KernelHost;

internal sealed class KernelPersistenceModeResolver(PersistenceMode defaultMode) : IRuntimePersistenceModeResolver
{
    public PersistenceMode Default => defaultMode;

    // An activation strategy needs recorded runs, so the default cannot make the runs of such a workflow Ephemeral.
    public PersistenceMode Resolve(WorkflowExecutable executable) => executable.PersistenceMode ??
        (defaultMode == PersistenceMode.Ephemeral && executable.ActivationStrategy is not null ? PersistenceMode.Balanced : defaultMode);
}
