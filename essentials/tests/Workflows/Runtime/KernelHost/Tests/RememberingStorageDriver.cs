using System.Text.Json;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;

namespace Elsa.Workflows.Runtime.KernelHost.Tests;

/// <summary>A host's own storage driver, as a customer writes one for a blob store: the run holds only each blob's name.</summary>
internal sealed class RememberingStorageDriver(string key = RememberingStorageDriver.Key) : IRuntimeDurableValueStorageDriver
{
    public const string Key = "Acme.BlobStorageDriver";

    /// <summary>The stored values in the order they were stored, with the place each was stored for.</summary>
    public List<(string Location, string Value)> Stored { get; } = [];

    /// <summary>How often a value was fetched from the store.</summary>
    public int Fetches { get; private set; }

    public bool Fails { get; set; }

    public string DriverKey => key;

    public ValueTask<JsonElement> EncodeAsync(JsonElement value, RuntimeStoredValueContext context, CancellationToken cancellationToken = default)
    {
        if (Fails) throw new IOException("The blob store is unavailable.");
        Stored.Add((context.ValueKey, value.GetRawText()));
        return ValueTask.FromResult(JsonSerializer.SerializeToElement(new { blob = $"blob-{Stored.Count}" }));
    }

    public ValueTask<JsonElement> DecodeAsync(JsonElement encoding, RuntimeStoredValueContext context, CancellationToken cancellationToken = default)
    {
        if (Fails) throw new IOException("The blob store is unavailable.");
        Fetches++;
        var number = int.Parse(encoding.GetProperty("blob").GetString()!["blob-".Length..]);
        return ValueTask.FromResult(JsonSerializer.Deserialize<JsonElement>(Stored[number - 1].Value));
    }
}
