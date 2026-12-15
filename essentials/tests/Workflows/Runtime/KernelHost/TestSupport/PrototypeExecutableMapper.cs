using Elsa.Workflows.Runtime.Core.Models;
using Kernel.Native;

namespace Elsa.Workflows.Runtime.KernelHost.TestSupport;

/// <summary>Maps executable fixtures with the standalone simulator's test activities.</summary>
public static class PrototypeExecutableMapper
{
    public static Workflow Map(WorkflowExecutable executable, KernelHostCapabilities? capabilities = null) =>
        NativeExecutableMapper.MapPrototype(executable, key => PrototypeHttpMapping.Find(key) ?? PrototypeCompositeCatalog.Find(key), capabilities);
}
