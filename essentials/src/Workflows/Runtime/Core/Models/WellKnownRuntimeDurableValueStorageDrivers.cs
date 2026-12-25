namespace Elsa.Workflows.Runtime.Core.Models;

/// <summary>The keys of the storage that Elsa supplies. Any other key belongs to a driver the host registers.</summary>
public static class WellKnownRuntimeDurableValueStorageDrivers
{
    /// <summary>Keeps a value in the run's own state. A member that names no driver uses it.</summary>
    public const string Json = "elsa.json";

    /// <summary>
    /// Keeps a value in the process that runs the workflow, for one burst of work, and never stores it. The next burst
    /// starts from the declared default.
    /// </summary>
    public const string Memory = "elsa.memory";
}
