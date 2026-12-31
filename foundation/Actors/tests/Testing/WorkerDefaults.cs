using Elsa.Actors.Durable;

namespace Elsa.Actors.Testing;

/// <summary>Exposes the worker's actual cache limit to the host memory checks.</summary>
public static class WorkerDefaults
{
    public static int MaxEndedInstances => new WorkerOptions().MaxEndedInstances;
}
