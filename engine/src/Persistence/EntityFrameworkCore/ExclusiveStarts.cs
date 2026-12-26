using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore;
using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities;
using Elsa.Workflows.Engine.Actors;
using Microsoft.EntityFrameworkCore;
using Contract = Elsa.Workflows.Engine.Contracts;
using StoredActor = Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities.InstanceEntity;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

/// <summary>
/// Keeps two workflows with the same <see cref="StartSpec.ExclusiveKey"/> from running at once. A workflow takes its key in the transaction
/// that creates it. It never gives the key back: the next start sees that the holder has ended and takes the key over. So nothing that
/// ends a workflow has to know about keys.
/// </summary>
internal static class ExclusiveStarts
{
    /// <summary>Makes other starts with the key wait until the transaction ends. The next one then sees what this one committed.</summary>
    [CrossesPartitions(CrossPartitionWork.ExclusiveStart)]
    internal static Task LockAsync(StoreTransaction store, string tenant, string exclusiveKey, CancellationToken token) =>
        store.Dialect.LockKeysAsync(store.Db, [$"exclusive-start:{tenant}_{Digest(exclusiveKey)}"], token);

    /// <summary>
    /// Gives the locked key to the workflow <paramref name="reference"/>, which is saved with what else changes in the transaction. Throws
    /// <see cref="RootAdmissionRefused"/> when another workflow holds the key.
    /// </summary>
    internal static async Task RequireAsync(StoreTransaction store, string tenant, string exclusiveKey, string reference, CancellationToken token)
    {
        if (await TryTakeAsync(store, tenant, exclusiveKey, reference, token) is { } holder)
            throw new RootAdmissionRefused(Contract.RefusalReason.AlreadyRunning, retryAfter: null, new(holder));
    }

    /// <summary>
    /// Takes the key for a workflow that was created without it. Returns the workflow that holds the key, or null when
    /// <paramref name="reference"/> holds it now. The same workflow can ask again.
    /// </summary>
    internal static async Task<string?> ClaimAsync(StoreTransaction store, string tenant, string reference, string exclusiveKey, CancellationToken token)
    {
        await LockAsync(store, tenant, exclusiveKey, token);
        var holder = await TryTakeAsync(store, tenant, exclusiveKey, reference, token);
        await store.Engine.SaveChangesAsync(token);
        return holder;
    }

    private static async Task<string?> TryTakeAsync(StoreTransaction store, string tenant, string exclusiveKey, string reference, CancellationToken token)
    {
        var key = Digest(exclusiveKey);
        // Held, because deleting the holder's data also deletes this row.
        var held = await store.Dialect.Hold<ExclusiveStartEntity>(store.Engine, "\"Tenant\" = {0} AND \"Key\" = {1}", tenant, key)
            .SingleOrDefaultAsync(token);
        if (held is not null && held.Reference != reference && await IsActiveAsync(store.Engine, held.Reference, token)) return held.Reference;
        if (held is null) store.Engine.Add(held = new() { Tenant = tenant, Key = key });
        held.Reference = reference;
        return null;
    }

    private static string Digest(string exclusiveKey) => FoundationRootCreator.OperationDigest(exclusiveKey);

    // A workflow has no actor before its first turn, and one that failed but can be resumed has not ended.
    private static Task<bool> IsActiveAsync(EngineDbContext engine, string reference, CancellationToken token) =>
        engine.Set<RootBirthEntity>().AnyAsync(birth => birth.Reference == reference && !engine.Set<StoredActor>().Any(actor =>
            actor.Id == birth.Actor && actor.Partition == birth.Partition && (actor.TerminalAt != null || actor.Retired)), token);
}
