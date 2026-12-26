using System.Text.Json;

namespace Elsa.Workflows.Runtime.Core.Models;

/// <summary>
/// Runtime-owned, stable description of how an executable node is activated. The consumer key and
/// schema version are durable wire identities; the payload remains opaque outside the matching
/// Runtime consumer.
/// </summary>
public sealed record RuntimeActivityDescriptor
{
    public const string InitialSchemaVersion = "1";

    public RuntimeActivityDescriptor(string consumerKey, string schemaVersion, JsonElement payload)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(consumerKey);
        ArgumentException.ThrowIfNullOrWhiteSpace(schemaVersion);

        ConsumerKey = consumerKey;
        SchemaVersion = schemaVersion;
        Payload = payload.Clone();
    }

    public string ConsumerKey { get; }
    public string SchemaVersion { get; }
    public JsonElement Payload { get; }
}

/// <summary>An exact Runtime consumer/schema pair required to activate retained executable material.</summary>
public sealed record RuntimeRequirement
{
    public RuntimeRequirement(string consumerKey, string schemaVersion)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(consumerKey);
        ArgumentException.ThrowIfNullOrWhiteSpace(schemaVersion);

        ConsumerKey = consumerKey;
        SchemaVersion = schemaVersion;
    }

    public string ConsumerKey { get; }
    public string SchemaVersion { get; }
}

/// <summary>
/// An exact stable durable-value storage-driver capability required by retained executable material.
/// This is deliberately separate from <see cref="RuntimeRequirement"/>: storage drivers encode values,
/// while activity consumers construct executable nodes, and the two registries have different contracts.
/// </summary>
public sealed record RuntimeStorageDriverRequirement
{
    public RuntimeStorageDriverRequirement(string driverKey)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(driverKey);
        DriverKey = driverKey;
    }

    public string DriverKey { get; }
}

/// <summary>Stable first-party Runtime consumer keys. These values are independent of CLR names.</summary>
public static class WellKnownRuntimeActivityConsumers
{
    public const string GraphActivity = "elsa.graph-activity";

    /// <summary>The reserved descriptor type of an intrinsic node, which the engine runs itself.</summary>
    public const string Intrinsic = "intrinsic";
}
