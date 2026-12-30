using Elsa.Actors.Core;
using Elsa.Actors.Persistence.EntityFrameworkCore.Commits;
using Elsa.Actors.Persistence.Schema.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Kinds = Elsa.Actors.Durable.Kinds;
using StoredActor = Elsa.Actors.Persistence.Schema.EntityFrameworkCore.InstanceEntity;
using StoredMessage = Elsa.Actors.Persistence.Schema.EntityFrameworkCore.MessageEntity;

namespace Elsa.Actors.Persistence.EntityFrameworkCore;

/// <summary>A birth identifies the actor before its first turn and after retirement, until the final sweep.</summary>
[System.Diagnostics.CodeAnalysis.Experimental("ELSAEXP001")]
public static class ActorBirths
{
    // Keep these queries in the caller's snapshot or delivery transaction. A schedule joins its own rows to the birth.
    public static IQueryable<Birth> Query(DbContext engine) =>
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

    /// <summary>The fields that identify an exact first turn, even after its start receipt expires.</summary>
    public sealed record Root(string Tenant, string Reference, string Actor, int Partition, string Creator, long FirstRevision, string Fingerprint);

    private static IQueryable<RootBirthEntity> Find(DbContext engine, Root root) =>
        engine.Set<RootBirthEntity>().Where(birth => birth.Tenant == root.Tenant && birth.Reference == root.Reference &&
            birth.Actor == root.Actor && birth.Partition == root.Partition && birth.Creation == 1 && birth.Creator == root.Creator &&
            birth.FirstRevision == root.FirstRevision && birth.Fingerprint == root.Fingerprint);

    public static Task<bool> IsBornAsync(DbContext engine, Root root, CancellationToken token) =>
        Find(engine, root).AnyAsync(token);

    public static Task<bool> IsRetiredAsync(DbContext engine, Root root, CancellationToken token) =>
        Find(engine, root).AnyAsync(birth => engine.Set<StoredActor>().Any(row =>
            row.Id == birth.Actor && row.Partition == birth.Partition && row.Tenant == birth.Tenant &&
            row.Reference == birth.Reference && row.Retired && row.Status != (int)ActorStatus.Running &&
            row.TerminalRevision > 0 && row.TerminalAt != null && row.WriteRevision == row.Revision), token);

    // A reference, actor or creator on its own still rules out proof of absence.
    public static IQueryable<string> PossibleMatches(DbContext engine, Root root, IQueryable<string> references) =>
        references.Where(reference => reference == root.Reference)
            .Concat(engine.Set<RootBirthEntity>().Where(birth => birth.Reference == root.Reference || birth.Actor == root.Actor)
                .Select(birth => birth.Reference))
            .Concat(engine.Set<StoredActor>().Where(row => row.Partition == root.Partition && row.Id == root.Actor).Select(row => row.Id))
            .Concat(engine.Set<StoredMessage>().Where(message => message.InboxScope == 0 && message.Id == root.Creator).Select(message => message.Id));

    // Executable protection follows the actor address. An exact birth proof also checks the tenant and reference.
    public static IQueryable<ExecutableBinding> ExecutableBindings(DbContext engine) =>
        engine.Set<RootBirthEntity>().Select(birth => new ExecutableBinding
        {
            Tenant = birth.Tenant, Reference = birth.Reference, Executable = birth.Executable,
            Retired = engine.Set<StoredActor>().Any(row => row.Id == birth.Actor && row.Partition == birth.Partition && row.Retired)
        });

    public sealed class ExecutableBinding
    {
        public required string Tenant { get; init; }
        public required string Reference { get; init; }
        public required string? Executable { get; init; }
        public required bool Retired { get; init; }
    }

    internal static void Add(DbContext engine, Root root, string? executable) =>
        engine.Add(new RootBirthEntity
        {
            Tenant = root.Tenant, Reference = root.Reference, Actor = root.Actor, Partition = root.Partition, Creation = 1,
            Creator = root.Creator, FirstRevision = root.FirstRevision, Fingerprint = root.Fingerprint, Executable = executable
        });

    internal static void AddReceipt(DbContext engine, string tenant, string operation, string reference, long until) =>
        engine.Add(new StartReceiptEntity { Tenant = tenant, Operation = operation, Reference = reference, Until = until });

    internal static async Task<bool> TryClaimReceiptAsync(EngineDialect dialect, DbContext engine,
        string tenant, string operation, string reference, long now, long until, CancellationToken token)
    {
        var receipt = await dialect.Hold<StartReceiptEntity>(engine, "\"Tenant\" = {0} AND \"Operation\" = {1}", tenant, operation)
            .SingleOrDefaultAsync(token);
        if (receipt?.Until >= now) return false;

        if (receipt is null) AddReceipt(engine, tenant, operation, reference, until);
        else (receipt.Reference, receipt.Until) = (reference, until);
        return true;
    }

    internal sealed record PendingCreator(string Reference, string? Start);

    public sealed class Birth
    {
        public required string Reference { get; init; }
        public required string Tenant { get; init; }
        public required string Actor { get; init; }
        public required int Partition { get; init; }
        public required long Creation { get; init; }
        public required string Creator { get; init; }
        public required string Fingerprint { get; init; }
        public required bool Retired { get; init; }
    }
}
