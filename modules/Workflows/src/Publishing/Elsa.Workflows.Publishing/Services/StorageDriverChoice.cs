using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;

namespace Elsa.Workflows.Publishing.Services;

/// <summary>
/// The storage driver a definition names for a variable, input or output. Publication refuses one that this host cannot
/// honour, so a value is never silently stored in another place than the author chose.
/// </summary>
internal static class StorageDriverChoice
{
    /// <summary>
    /// Returns the chosen driver's key, or null when the run's own state keeps the value: for <c>elsa.json</c>, or for no
    /// driver, which means the same.
    /// </summary>
    public static string? Resolve(IRuntimeDurableValueStorageDriverRegistry? drivers, string? driverKey, string typeAlias, string member)
    {
        if (IsRunState(driverKey)) return null;
        if (drivers?.Contains(driverKey!) != true)
            throw new ArgumentException($"VF-ACT-005: {member} uses storage driver '{driverKey}', which this host has not registered. " +
                $"Register a storage driver under that key, or choose one of: {string.Join(", ", (drivers?.DriverKeys ?? []).Select(key => $"'{key}'"))}.");
        if (!drivers.Stores(driverKey!, typeAlias))
            throw new ArgumentException($"VF-ACT-005: {member} uses storage driver '{driverKey}', which does not store values of type '{typeAlias}'. " +
                "Choose another storage driver or type.");
        return driverKey;
    }

    /// <summary>
    /// Refuses a driver on an activity's argument. A driver keeps a declared variable, input or output; what is passed to an
    /// activity follows that activity's own persistence.
    /// </summary>
    public static void RefuseOnArgument(string? driverKey, string member)
    {
        if (!IsRunState(driverKey))
            throw new ArgumentException($"VF-ACT-005: {member} names storage driver '{driverKey}'. " +
                "Only a variable, or an input or output of a workflow or reusable activity, chooses a storage driver. Remove it here.");
    }

    private static bool IsRunState(string? driverKey) =>
        string.IsNullOrWhiteSpace(driverKey) || StringComparer.Ordinal.Equals(driverKey, WellKnownRuntimeDurableValueStorageDrivers.Json);
}
