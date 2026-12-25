using System.Text.Json;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Exceptions;
using Elsa.Workflows.Runtime.Core.Models;

namespace Elsa.Workflows.Runtime.Services.Values;

/// <summary>
/// The storage drivers registered on this host, and the memory-only storage that the runtime provides without a driver.
/// </summary>
public sealed class RuntimeDurableValueStorageDriverRegistry : IRuntimeDurableValueStorageDriverRegistry
{
    private readonly IReadOnlyDictionary<string, IRuntimeDurableValueStorageDriver> _drivers;

    public RuntimeDurableValueStorageDriverRegistry(IEnumerable<IRuntimeDurableValueStorageDriver> drivers)
    {
        ArgumentNullException.ThrowIfNull(drivers);
        var snapshot = new Dictionary<string, IRuntimeDurableValueStorageDriver>(StringComparer.Ordinal);
        foreach (var driver in drivers)
        {
            ArgumentNullException.ThrowIfNull(driver);
            ArgumentException.ThrowIfNullOrWhiteSpace(driver.DriverKey);
            if (IsMemory(driver.DriverKey))
                throw new InvalidOperationException($"Durable-value storage driver key '{driver.DriverKey}' belongs to the runtime. Register the driver under another key.");
            if (!snapshot.TryAdd(driver.DriverKey, driver))
                throw new InvalidOperationException($"Durable-value storage driver '{driver.DriverKey}' is registered more than once.");
        }

        _drivers = snapshot;
        DriverKeys = snapshot.Keys.Append(WellKnownRuntimeDurableValueStorageDrivers.Memory).Order(StringComparer.Ordinal).ToArray();
    }

    public IRuntimeDurableValueStorageDriver GetRequired(string driverKey)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(driverKey);
        return _drivers.TryGetValue(driverKey, out var driver)
            ? driver
            : throw new RuntimeDurableValueStorageDriverNotFoundException(driverKey);
    }

    public bool Contains(string driverKey)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(driverKey);
        return IsMemory(driverKey) || _drivers.ContainsKey(driverKey);
    }

    public bool Stores(string driverKey, string typeAlias) =>
        IsMemory(driverKey) || _drivers.TryGetValue(driverKey, out var driver) && driver.Stores(typeAlias);

    public IReadOnlyCollection<string> DriverKeys { get; }

    private static bool IsMemory(string driverKey) => StringComparer.Ordinal.Equals(driverKey, WellKnownRuntimeDurableValueStorageDrivers.Memory);
}

/// <summary>The driver behind <c>elsa.json</c>: the value is its own encoding, so the run's state holds it.</summary>
public sealed class JsonRuntimeDurableValueStorageDriver : IRuntimeDurableValueStorageDriver
{
    public string DriverKey => WellKnownRuntimeDurableValueStorageDrivers.Json;

    public ValueTask<JsonElement> EncodeAsync(JsonElement value, RuntimeStoredValueContext context, CancellationToken cancellationToken = default) =>
        ValueTask.FromResult(value);

    public ValueTask<JsonElement> DecodeAsync(JsonElement encoding, RuntimeStoredValueContext context, CancellationToken cancellationToken = default) =>
        ValueTask.FromResult(encoding);
}
