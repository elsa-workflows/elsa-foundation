using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;

namespace Elsa.Workflows.Runtime.KernelHost;

internal sealed class KernelPersistenceModeResolver(PersistenceMode defaultMode) : IRuntimePersistenceModeResolver
{
    public PersistenceMode Default => defaultMode;

    public PersistenceMode Resolve(WorkflowExecutable executable) => executable.PersistenceMode ?? defaultMode;
}
