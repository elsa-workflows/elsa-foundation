using Activities = Elsa.Activities;
using Elsa.Workflows.Runtime.Core.Models;
using Kernel.Native;

namespace Elsa.Workflows.Runtime.KernelHost.TestSupport;

/// <summary>Maps executable fixtures with the standalone simulator's test activities.</summary>
public static class PrototypeExecutableMapper
{
    public static Workflow Map(WorkflowExecutable executable, KernelHostCapabilities? capabilities = null) =>
        Map(executable, capabilities, null);

    internal static Workflow Map(WorkflowExecutable executable, KernelHostCapabilities? capabilities, Func<string, string?>? refusal) =>
        NativeExecutableMapper.MapPrototype(executable, key => PrototypeHttpMapping.Find(key) ?? PrototypeWaitingActivityShapes.Types.GetValueOrDefault(key) ??
            PrototypeCompositeCatalog.Find(key), FindShape, capabilities, refusal);

    public static IReadOnlyDictionary<string, Type> WaitingActivities => PrototypeWaitingActivityShapes.Types;

    public static Activities.ActivityRegistration Register(Activities.ActivityRegistration registration, Type activity) =>
        LegacyActivitySource.Register(registration, activity, prototypeShape: FindShape(activity) ??
            throw new InvalidOperationException($"No prototype shape for {activity.Name}."));

    private static PrototypeActivityShape? FindShape(Type activity) =>
        PrototypeWaitingActivityShapes.Find(activity) ?? PrototypeHttpMapping.FindShape(activity) ??
        (PrototypeCompositeCatalog.Inputs(activity) is { } inputs ? new(activity, inputs.Aliases, inputs.BoundMarkers) : null);
}
