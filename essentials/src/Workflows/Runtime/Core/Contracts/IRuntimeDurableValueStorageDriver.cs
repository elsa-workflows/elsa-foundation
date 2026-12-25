using System.Text.Json;
using Elsa.Workflows.Runtime.Core.Models;

namespace Elsa.Workflows.Runtime.Core.Contracts;

/// <summary>
/// Keeps values for the workflow variables, inputs and outputs that name its key, instead of the run's own state.
/// A host registers one implementation for each kind of storage it offers.
/// </summary>
/// <remarks>
/// The run records only what <see cref="EncodeAsync"/> returns, such as a blob's name, and gives exactly that back to
/// <see cref="DecodeAsync"/>, possibly on another host. Null is recorded by the run itself and never reaches a driver.
/// </remarks>
public interface IRuntimeDurableValueStorageDriver
{
    /// <summary>The key a definition names this driver by. Published workflows keep it, so it never changes.</summary>
    string DriverKey { get; }

    /// <summary>Whether this driver can keep values of a type, by the type's alias. Publication refuses the others.</summary>
    bool Stores(string typeAlias) => true;

    /// <summary>
    /// Stores a value and returns what finds it again. Work that could not be saved runs again, and an earlier encoding
    /// can still be read, so an implementation writes new data each time instead of replacing what it wrote before.
    /// </summary>
    ValueTask<JsonElement> EncodeAsync(JsonElement value, RuntimeStoredValueContext context, CancellationToken cancellationToken = default);

    /// <summary>Reads the value an earlier <see cref="EncodeAsync"/> returned <paramref name="encoding"/> for.</summary>
    ValueTask<JsonElement> DecodeAsync(JsonElement encoding, RuntimeStoredValueContext context, CancellationToken cancellationToken = default);
}

/// <summary>Resolves the storage drivers of this host, the two that Elsa supplies included, by their stable key.</summary>
public interface IRuntimeDurableValueStorageDriverRegistry
{
    /// <summary>Returns the driver a host registered under <paramref name="driverKey"/>.</summary>
    IRuntimeDurableValueStorageDriver GetRequired(string driverKey);

    /// <summary>Whether a definition can name <paramref name="driverKey"/> on this host.</summary>
    bool Contains(string driverKey);

    /// <summary>Whether the driver under <paramref name="driverKey"/> is available and keeps values of the type.</summary>
    bool Stores(string driverKey, string typeAlias);

    IReadOnlyCollection<string> DriverKeys { get; }
}
