using Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore;
using Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore.Entities;
using Kernel.Foundation.Hosting;
using Microsoft.EntityFrameworkCore;
using Contract = Kernel.Foundation.Contracts;
using StoredActor = Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore.Entities.InstanceEntity;

namespace Kernel.EntityFramework;

/// <summary>
/// Keeps two workflows with the same <see cref="StartSpec.ExclusiveKey"/> from running at once. A workflow takes its key in the transaction
/// that creates it. It never gives the key back: the next start sees that the holder has ended and takes the key over. So nothing that
/// ends a workflow has to know about keys.
/// </summary>
internal static class ExclusiveStarts
{
    /// <summary>
    /// Runs <paramref name="create"/>, which adds the workflow <paramref name="reference"/> in the open transaction of <paramref name="db"/>.
    /// Both functions return the workflow that an earlier start of the same operation created, or null. Throws
    /// <see cref="RootAdmissionRefused"/> when another workflow holds the key.
    /// </summary>
    internal static async Task<string?> CreateAsync(KernelDb db, string tenant, StartSpec start, string reference,
        Func<CancellationToken, Task<string?>> findStarted, Func<CancellationToken, Task<string?>> create, CancellationToken token)
    {
        if (start.ExclusiveKey is null) return await create(token);
        var key = FoundationRootCreator.OperationDigest(start.ExclusiveKey);
        var dialect = EngineDialect.For(db);
        await LockAsync(db, tenant, key, token);
        // A repeated start asks for the workflow it created before, which may still hold the key.
        if (await findStarted(token) is { } earlier) return earlier;

        await using var engine = dialect.Open(db);
        var held = await HoldAsync(dialect, engine, tenant, key, token);
        if (held is not null && await IsActiveAsync(engine, held.Reference, token))
            throw new RootAdmissionRefused(Contract.RefusalReason.AlreadyRunning, retryAfter: null, new(held.Reference));

        if (await create(token) is { } winner) return winner;
        await TakeAsync(engine, held, tenant, key, reference, token);
        return null;
    }

    /// <summary>
    /// Takes the key for a workflow that was created without it, in the open transaction of <paramref name="db"/>. Returns the workflow
    /// that holds the key, or null when <paramref name="reference"/> holds it now. The same workflow can ask again.
    /// </summary>
    internal static async Task<string?> ClaimAsync(KernelDb db, string tenant, string reference, string exclusiveKey, CancellationToken token)
    {
        var key = FoundationRootCreator.OperationDigest(exclusiveKey);
        var dialect = EngineDialect.For(db);
        await LockAsync(db, tenant, key, token);
        await using var engine = dialect.Open(db);
        var held = await HoldAsync(dialect, engine, tenant, key, token);
        if (held?.Reference == reference) return null;
        if (held is not null && await IsActiveAsync(engine, held.Reference, token)) return held.Reference;
        await TakeAsync(engine, held, tenant, key, reference, token);
        return null;
    }

    // Each start with the key reads what the one before it committed.
    private static Task LockAsync(KernelDb db, string tenant, string key, CancellationToken token) =>
        EngineDialect.For(db).LockKeysAsync(db, [$"exclusive-start:{tenant}_{key}"], token);

    // Held, because deleting the holder's data also deletes this row.
    private static Task<ExclusiveStartEntity?> HoldAsync(EngineDialect dialect, ActorFoundationDbContext engine, string tenant, string key,
        CancellationToken token) =>
        dialect.Hold<ExclusiveStartEntity>(engine, "\"Tenant\" = {0} AND \"Key\" = {1}", tenant, key).SingleOrDefaultAsync(token);

    private static Task TakeAsync(ActorFoundationDbContext engine, ExclusiveStartEntity? held, string tenant, string key, string reference,
        CancellationToken token)
    {
        if (held is null) engine.Add(new ExclusiveStartEntity { Tenant = tenant, Key = key, Reference = reference });
        else held.Reference = reference;
        return engine.SaveChangesAsync(token);
    }

    // A workflow has no actor before its first turn, and one that failed but can be resumed has not ended.
    private static Task<bool> IsActiveAsync(ActorFoundationDbContext engine, string reference, CancellationToken token) =>
        engine.Set<RootBirthEntity>().AnyAsync(birth => birth.Reference == reference && !engine.Set<StoredActor>().Any(actor =>
            actor.Id == birth.Actor && actor.Partition == birth.Partition && (actor.TerminalAt != null || actor.Retired)), token);
}
