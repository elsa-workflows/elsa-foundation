using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Elsa.Actors.Addressing;
using Elsa.Actors.Storage;

namespace Elsa.Actors.Durable;

[System.Diagnostics.CodeAnalysis.Experimental("ELSAEXP001")]
public static class FoundationRootCreator
{
    public static string OperationDigest(string id) =>
        Convert.ToHexString(SHA256.HashData(DurableKeyJson.CodeUnits(id)));

    /// <summary>The most partitions a store can have, because a reference names its partition in three hexadecimal digits.</summary>
    internal const int MaxPartitions = 0x1000;

    public static bool IsGeneratedReference(string? reference) =>
        reference is { Length: 64 } && reference.AsSpan().IndexOfAnyExcept("0123456789ABCDEF") < 0;

    /// <summary>
    /// The reference of an actor: 64 uppercase hexadecimal digits. The first three are the actor's partition and the others come from
    /// a hash that only this store can make. So whoever holds a reference can tell where its actor lives without asking a store, which
    /// a deployment with several databases needs. Callers outside the engine treat a reference as opaque.
    /// </summary>
    public static string ReferenceFor(byte[] issuerKey, string tenant, CreationAddress address)
    {
        var partition = new InstanceRef(address.Id).Partition;
        // A database store refuses this many partitions when it is prepared. The store in memory takes any number.
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(partition, MaxPartitions);
        var id = Convert.ToBase64String(DurableKeyJson.CodeUnits(address.Id));
        var encoded = JsonSerializer.SerializeToUtf8Bytes(new { Tenant = tenant, Id = id, address.Creation });
        var hash = Convert.ToHexString(HMACSHA256.HashData(issuerKey, encoded));
        return string.Concat(partition.ToString("X3", CultureInfo.InvariantCulture), hash.AsSpan(3));
    }

    public static Message Create(InstanceRef address, string id, string digest, StartSpec spec, long? due, string? replyTo) =>
        new(id, address, Kinds.Start, spec.Input, Start: spec with { Creation = new(1, 0, digest) },
            Due: due, ReplyTo: replyTo, TargetCreation: 1)
        {
            StorageId = "root:" + address.Id,
            StoreStartInputOnce = true
        };

    public static void RequireCreator(string operation, StartSpec spec)
    {
        if (!FoundationMetadataLimits.IsOutsideMessageId(operation) || spec is { Parent: not null } or { Creation: not null } ||
            spec.ParentCreation != 0 || !FoundationMetadataLimits.FitsName(spec.Model))
            throw new ArgumentException("Invalid root creator metadata.");
        FoundationMetadataLimits.RequireContent(spec.Definition, nameof(spec), FoundationMetadataLimits.TypeDataBytes);
        FoundationMetadataLimits.RequireContent(spec.Input, nameof(spec), FoundationMetadataLimits.StartContentBytes);
    }
}
