using Microsoft.EntityFrameworkCore;

namespace Kernel.EntityFramework;

/// <summary>A schedule's host-owned key, qualified by the tenant on every store access.</summary>
internal readonly record struct ScheduleRootKey(string Definition, string Key)
{
    internal void Validate()
    {
        if (string.IsNullOrWhiteSpace(Definition) || string.IsNullOrWhiteSpace(Key) ||
            !FoundationMetadataLimits.FitsLiveWaitName(Definition) || !FoundationMetadataLimits.FitsLiveWaitName(Key))
            throw new ArgumentException("Invalid schedule root identity.");
    }

    // Creator operations are local to each generated root. The inventory row owns deduplication by key.
    internal string CreatorOperation => "schedule/" + FoundationRootCreator.OperationDigest(Key);
}

internal static class RootScheduleInventory
{
    internal static async Task<string?> FindAsync(KernelDb db, string tenant, ScheduleRootKey key, string actorType, CancellationToken token)
    {
        var entry = await RootScheduleStatements.For(db).FindRootAsync(db, tenant, key.Key, token);
        if (entry is null) return null;
        if (entry.Key != key.Key)
            throw new StoreFormatException("A schedule root differs from its exact inventory identity.");
        return RequireReference(entry, tenant, key.Definition, actorType);
    }

    internal static async Task<bool> MatchesAsync(KernelDb db, string tenant, ScheduleRootKey key, string actorType,
        string reference, string actor, int partition, CancellationToken token)
    {
        var entry = await RootScheduleStatements.For(db).FindRootAsync(db, tenant, key.Key, token);
        return entry is not null && entry.Key == key.Key && entry.Definition == key.Definition &&
            entry.ActorType == actorType && entry.BirthActor == actor && entry.BirthPartition == partition &&
            RequireReference(entry, tenant, key.Definition, actorType) == reference;
    }

    private static string RequireReference(RootScheduleStatements.InventoryRow entry, string tenant, string definition, string actorType)
    {
        if (entry.BirthTenant != tenant || entry.Definition != definition || entry.ActorType != actorType ||
            !FoundationRootCreator.IsGeneratedReference(entry.Reference) ||
            entry.BirthCreation != 1 || entry.BirthPartition is not { } partition || entry.BirthActor is not { } actor ||
            entry.BirthCreator != "root:" + actor)
            throw new StoreFormatException("A schedule root differs from its exact inventory identity.");
        var prefix = InstanceRef.In(partition, ScheduleNamePrefix(tenant)).Id;
        if (!actor.StartsWith(prefix, StringComparison.Ordinal) || !Guid.TryParseExact(actor.AsSpan(prefix.Length), "N", out _))
            throw new StoreFormatException("A schedule root differs from its exact inventory identity.");
        return entry.Reference;
    }

    internal static Message BuildCreator(ScheduleRootKey key, string tenant, StartSpec specification, byte[] issuer, int partitions,
        out string reference)
    {
        var name = ScheduleNamePrefix(tenant) + Guid.NewGuid().ToString("N");
        var actor = InstanceRef.In(InstanceRef.Spread(name, partitions), name);
        reference = FoundationRootCreator.ReferenceFor(issuer, tenant, new(actor.Id, 1));
        var operation = key.CreatorOperation;
        return FoundationRootCreator.Create(actor, operation, FoundationRootCreator.OperationDigest(operation), specification, null, null);
    }

    internal static string RequireActorType(string? configuredActorType)
    {
        if (string.IsNullOrWhiteSpace(configuredActorType) || !FoundationMetadataLimits.FitsName(configuredActorType))
            throw new NotSupportedException("Schedule roots require a host-bound actor type.");
        return configuredActorType;
    }

    internal static StartSpec CreatorSpecification(ScheduleRootKey key, string actorType, string typeData)
    {
        ArgumentNullException.ThrowIfNull(typeData);
        var result = new StartSpec(actorType, typeData, History: History.Minimal);
        FoundationRootCreator.RequireCreator(key.CreatorOperation, result);
        return result;
    }

    private static string ScheduleNamePrefix(string tenant) => tenant + "_schedule_";
}
