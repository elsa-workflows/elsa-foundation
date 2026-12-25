using Elsa.Workflows.Runtime.Core.Models;
using Elsa3.Models;

namespace Elsa3.Mapping.Conversion;

/// <summary>What the report says about a member on a custom storage driver. <paramref name="Metadata"/> names the member and the driver, so a report never has to parse the message.</summary>
internal sealed record Elsa3StorageDriverNotice(string Message, string Guidance, IReadOnlyDictionary<string, string> Metadata);

/// <summary>
/// Converts the storage driver of an Elsa 3 variable, input or output to the Elsa 4 driver that keeps the value in the same
/// place. Elsa 3's Memory driver lived in the scope of one burst: after a wait the value was the declared default again,
/// which is what <c>elsa.memory</c> does. A custom driver keeps its type name as the key under which the host registers its port.
/// </summary>
internal static class Elsa3StorageDrivers
{
    /// <summary>The Elsa 4 driver key for an Elsa 3 storage driver type name, with or without its assembly; <c>null</c> for the default, storage with the workflow instance.</summary>
    public static string? KeyOf(string? storageDriverTypeName)
    {
        if (string.IsNullOrWhiteSpace(storageDriverTypeName))
            return null;
        // A generic type names the assemblies of its arguments between brackets; its own comes after them.
        var assembly = storageDriverTypeName.IndexOf(',', storageDriverTypeName.LastIndexOf(']') + 1);
        return (assembly < 0 ? storageDriverTypeName : storageDriverTypeName[..assembly]).Trim() switch
        {
            "Elsa.Workflows.WorkflowInstanceStorageDriver" or "WorkflowInstanceStorageDriver" or
                "Elsa.Workflows.Services.WorkflowStorageDriver" or "WorkflowStorageDriver" => null,
            "Elsa.Workflows.MemoryStorageDriver" or "MemoryStorageDriver" => WellKnownRuntimeDurableValueStorageDrivers.Memory,
            var custom => custom
        };
    }

    /// <summary>
    /// The driver that the target host must register for a <paramref name="memberKind"/> (<c>Variable</c>, <c>Input</c> or
    /// <c>Output</c>) named <paramref name="memberName"/>; <c>null</c> when Elsa 4 supplies the storage itself.
    /// </summary>
    public static Elsa3StorageDriverNotice? DescribeRequired(string memberKind, string memberName, string? storageDriverTypeName)
    {
        if (KeyOf(storageDriverTypeName) is not { } key || key == WellKnownRuntimeDurableValueStorageDrivers.Memory)
            return null;

        return new(
            $"{memberKind} '{memberName}' uses the custom Elsa 3 storage driver '{key}'. It converts to an Elsa 4 storage driver with the same name, which the host must register.",
            $"Port the driver to Elsa 4 and register it under the key '{key}' on every host that publishes or runs this workflow; a host without it refuses the workflow. " +
            "When the value may be stored with the workflow instance, select the Workflow Instance storage driver in Elsa 3 instead and run the migration again. " +
            "docs/migration/elsa3-storage-drivers.md shows both.",
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [$"{memberKind}Name"] = memberName,
                ["StorageDriverType"] = storageDriverTypeName!.Trim(),
                [Elsa3MigrationDiagnosticMetadataKeys.ComponentName] = key
            });
    }
}
