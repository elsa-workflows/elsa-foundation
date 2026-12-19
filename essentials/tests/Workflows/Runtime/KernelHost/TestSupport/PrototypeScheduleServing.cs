using Kernel.Native;

namespace Elsa.Workflows.Runtime.KernelHost.TestSupport;

public static class PrototypeScheduleServing
{
    public static KernelServing WithPrototypeSchedules(this KernelServing serving, Func<string, string?>? cronError = null)
    {
        serving.PrototypeScheduleStarts = workflow => [.. PrototypeSchedules.ForPublications([workflow], cronError).All];
        return serving;
    }
}
