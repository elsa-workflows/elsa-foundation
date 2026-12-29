using Elsa.Actors.Core;
using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities;
using Microsoft.EntityFrameworkCore;
using Kinds = Elsa.Workflows.Engine.Durable.Kinds;
using StoredActor = Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities.InstanceEntity;
using StoredMessage = Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities.MessageEntity;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

/// <summary>A birth identifies the actor before its first turn and after retirement, until the final sweep.</summary>
internal static class ActorBirths
{
    // Keep these queries in the caller's snapshot or delivery transaction. A schedule joins its own rows to the birth.
    internal static IQueryable<Birth> Query(DbContext engine) =>
        engine.Set<RootBirthEntity>().Select(birth => new Birth
        {
            Reference = birth.Reference, Tenant = birth.Tenant, Actor = birth.Actor, Partition = birth.Partition,
            Creation = birth.Creation, Creator = birth.Creator, Fingerprint = birth.Fingerprint,
            Retired = engine.Set<StoredActor>().Any(row => row.Id == birth.Actor && row.Partition == birth.Partition &&
                row.Tenant == birth.Tenant && row.Reference == birth.Reference && row.Retired)
        });

    internal static Task<ActorStatus?> ReadStatusAsync(DbContext engine, string tenant, string reference, CancellationToken token) =>
        engine.Set<RootBirthEntity>().Where(birth => birth.Tenant == tenant && birth.Reference == reference)
            .Join(engine.Set<StoredActor>(), birth => birth.Actor, workflow => workflow.Id, (_, workflow) => (ActorStatus?)workflow.Status)
            .SingleOrDefaultAsync(token);

    internal static Task<string?> ReadFingerprintAsync(DbContext engine, string tenant, string reference, CancellationToken token) =>
        engine.Set<RootBirthEntity>().Where(birth => birth.Tenant == tenant && birth.Reference == reference)
            .Select(birth => birth.Fingerprint).SingleOrDefaultAsync(token);

    internal static async Task<bool> IsDeletedAsync(DbContext engine, string tenant, string reference, CancellationToken token)
    {
        // A missing birth counts as deleted. A birth in another tenant does not.
        return await engine.Set<RootBirthEntity>().Where(birth => birth.Reference == reference)
            .Select(birth => (bool?)(birth.Tenant == tenant && engine.Set<StoredActor>().Any(row => row.Id == birth.Actor && row.Retired)))
            .SingleOrDefaultAsync(token) ?? true;
    }

    internal static Task<List<PendingCreator>> ReadPendingAsync(DbContext engine, string tenant, string? after, int limit,
        CancellationToken token)
    {
        // The birth and its creator message commit together. The first turn settles the message.
        // A preparation or a retained receipt alone is not a pending start.
        var creators = engine.Set<StoredMessage>().Where(message => !message.Done && message.InboxScope == 0 && message.Kind == Kinds.Start);
        return (
            from message in creators
            join birth in engine.Set<RootBirthEntity>() on message.Target equals birth.Actor
            where birth.Tenant == tenant && birth.Creator == message.Id && birth.Partition == message.Partition &&
                  (after == null || string.Compare(birth.Reference, after) > 0)
            orderby birth.Reference
            select new PendingCreator(birth.Reference, message.Start)).Take(limit).ToListAsync(token);
    }

    internal sealed record PendingCreator(string Reference, string? Start);

    internal sealed class Birth
    {
        internal required string Reference { get; init; }
        internal required string Tenant { get; init; }
        internal required string Actor { get; init; }
        internal required int Partition { get; init; }
        internal required long Creation { get; init; }
        internal required string Creator { get; init; }
        internal required string Fingerprint { get; init; }
        internal required bool Retired { get; init; }
    }
}
