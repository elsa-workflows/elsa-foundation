using Elsa.Workflows.Runtime.Core.Models;
using Native = Kernel.Native;

namespace Elsa.Workflows.Runtime.KernelHost;

// Used only by the non-packable simulator. Installed nodes map through their normal activity registrations.
internal interface IPrototypeExecutableShape
{
    Type ActivityType { get; }

    void MapInputs(ExecutableNode source, Native.Node node, IReadOnlySet<string> consumed,
        Func<RuntimeInputBinding, string, Native.Binding?> mapBinding);

    (string Path, IReadOnlyList<string>? Picked)? MapResult(
        string producer, string projection, IReadOnlyList<string>? segments, string node, string input);

    Native.TestRunChildSelection? SelectTestChild(ExecutableNode source,
        IEnumerable<WorkflowExecutableDependency> children, bool required);

    string? Refuse(KernelHostCapabilities capabilities, Native.Workflow workflow, Native.Node node);
}
