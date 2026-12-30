using Elsa.Actors.Persistence.Schema.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace Elsa.Actors.Persistence.EntityFrameworkCore.Testing;

/// <summary>Queryable observations of the actual actor tables in an installed host.</summary>
public static class ActorTables
{
    public sealed class InstanceRow
    {
        public required string Id { get; init; }
        public required int Partition { get; init; }
        public required long Revision { get; init; }
        public required string State { get; init; }
        public required string? Header { get; init; }
        public required byte[]? StateWire { get; init; }
        public required long? TerminalRevision { get; init; }
        public required long? TerminalAt { get; init; }
    }

    public static IQueryable<InstanceRow> InstanceRows(this DbContext db) =>
        db.Set<InstanceEntity>().AsNoTracking().Select(row => new InstanceRow
        {
            Id = row.Id,
            Partition = row.Partition,
            Revision = row.Revision,
            State = row.State,
            Header = row.Header,
            StateWire = row.StateWire,
            TerminalRevision = row.TerminalRevision,
            TerminalAt = row.TerminalAt
        });

    public sealed class JournalEntryRow
    {
        public required string Actor { get; init; }
        public required int Partition { get; init; }
        public required long Position { get; init; }
        public required long Revision { get; init; }
    }

    public static IQueryable<JournalEntryRow> JournalEntryRows(this DbContext db) =>
        db.Set<JournalEntryEntity>().AsNoTracking().Select(row => new JournalEntryRow
        {
            Actor = row.Actor,
            Partition = row.Partition,
            Position = row.Position,
            Revision = row.Revision
        });

    public sealed class MessageRow
    {
        public required string Id { get; init; }
        public required string Target { get; init; }
        public required int Partition { get; init; }
        public required long Due { get; init; }
        public required string? Sender { get; init; }
        public required long Seen { get; init; }
    }

    public static IQueryable<MessageRow> MessageRows(this DbContext db) =>
        db.Set<MessageEntity>().AsNoTracking().Select(row => new MessageRow
        {
            Id = row.Id,
            Target = row.Target,
            Partition = row.Partition,
            Due = row.Due,
            Sender = row.Sender,
            Seen = row.Seen
        });

    public sealed class PartitionRow
    {
        public required int Id { get; init; }
        public required long Epoch { get; init; }
        public required string? Owner { get; init; }
    }

    public static IQueryable<PartitionRow> PartitionRows(this DbContext db) =>
        db.Set<PartitionEntity>().AsNoTracking().Select(row => new PartitionRow
        {
            Id = row.Id,
            Epoch = row.Epoch,
            Owner = row.Owner
        });

    public sealed class RootBirthRow
    {
        public required string Reference { get; init; }
        public required string Actor { get; init; }
        public required int Partition { get; init; }
        public required string Tenant { get; init; }
    }

    public static IQueryable<RootBirthRow> RootBirthRows(this DbContext db) =>
        db.Set<RootBirthEntity>().AsNoTracking().Select(row => new RootBirthRow
        {
            Reference = row.Reference,
            Actor = row.Actor,
            Partition = row.Partition,
            Tenant = row.Tenant
        });

    public sealed class WorkerAssignmentRow
    {
        public required string Tenant { get; init; }
        public required int Partition { get; init; }
        public required string JobKey { get; init; }
        public required int? Slot { get; init; }
        public required int AttemptNumber { get; init; }
        public required int FailedAttempts { get; init; }
        public required long? AvailableAt { get; init; }
        public required long? ReceiptUntil { get; init; }
        public required string Pool { get; init; }
        public required string Actor { get; init; }
        public required string? Worker { get; init; }
        public required long? EnteredAt { get; init; }
        public required string? PendingResult { get; init; }
    }

    public static IQueryable<WorkerAssignmentRow> WorkerAssignmentRows(this DbContext db) =>
        db.Set<WorkerAssignmentEntity>().AsNoTracking().Select(row => new WorkerAssignmentRow
        {
            Tenant = row.Tenant,
            Partition = row.Partition,
            JobKey = row.JobKey,
            Slot = row.Slot,
            AttemptNumber = row.AttemptNumber,
            FailedAttempts = row.FailedAttempts,
            AvailableAt = row.AvailableAt,
            ReceiptUntil = row.ReceiptUntil,
            Pool = row.Pool,
            Actor = row.Actor,
            Worker = row.Worker,
            EnteredAt = row.EnteredAt,
            PendingResult = row.PendingResult
        });

    public sealed class ActorListItemRow
    {
        public required int Status { get; init; }
        public required long? EndedAt { get; init; }
    }

    public static IQueryable<ActorListItemRow> ActorListItemRows(this DbContext db) =>
        db.Set<ActorListItemEntity>().AsNoTracking().Select(row => new ActorListItemRow
        {
            Status = row.Status,
            EndedAt = row.EndedAt
        });

    public sealed class NodeRow
    {
        public required string Id { get; init; }
        public required long LeaseUntil { get; init; }
        public required long SeenAt { get; init; }
    }

    public static IQueryable<NodeRow> NodeRows(this DbContext db) =>
        db.Set<NodeEntity>().AsNoTracking().Select(row => new NodeRow
        {
            Id = row.Id,
            LeaseUntil = row.LeaseUntil,
            SeenAt = row.SeenAt
        });

    public sealed class SubscriptionRow
    {
        public required string Actor { get; init; }
    }

    public static IQueryable<SubscriptionRow> SubscriptionRows(this DbContext db) =>
        db.Set<SubscriptionEntity>().AsNoTracking().Select(row => new SubscriptionRow
        {
            Actor = row.Actor
        });

    public sealed class StartReceiptRow
    {
        public required string Operation { get; init; }
        public required string Reference { get; init; }
    }

    public static IQueryable<StartReceiptRow> StartReceiptRows(this DbContext db) =>
        db.Set<StartReceiptEntity>().AsNoTracking().Select(row => new StartReceiptRow
        {
            Operation = row.Operation,
            Reference = row.Reference
        });

    public sealed class OperatorReceiptRow
    {
        public required string Operation { get; init; }
    }

    public static IQueryable<OperatorReceiptRow> OperatorReceiptRows(this DbContext db) =>
        db.Set<OperatorReceiptEntity>().AsNoTracking().Select(row => new OperatorReceiptRow
        {
            Operation = row.Operation
        });

    public sealed class DirectReceiptRow
    {
        public required string Operation { get; init; }
    }

    public static IQueryable<DirectReceiptRow> DirectReceiptRows(this DbContext db) =>
        db.Set<DirectReceiptEntity>().AsNoTracking().Select(row => new DirectReceiptRow
        {
            Operation = row.Operation
        });

    public static async Task SeedExpiryAsync(DbContext engine, string tenant, int expired, CancellationToken token)
    {
        var tomorrow = DateTimeOffset.UtcNow.AddDays(1).ToUnixTimeMilliseconds();
        engine.Add(new RootBirthEntity { Reference = "run", Tenant = tenant, Actor = "run", Creation = 1, Creator = "creator", FirstRevision = 1 });
        await engine.SaveChangesAsync(token);
        engine.Add(new MessageEntity { InboxScope = -4, Id = "kept", Target = "run", Kind = "event", KeepUntil = 1000, Done = true, KeptBy = 0 });
        foreach (var (id, until) in Enumerable.Range(1, expired).Select(n => ($"expired-{n}", 1000L)).Append(("current", tomorrow)))
            engine.AddRange(
                new MessageEntity { InboxScope = -4, Id = id, Target = "run", Kind = "event", KeepUntil = until, Done = true },
                new StartReceiptEntity { Tenant = tenant, Operation = id, Reference = "run", Until = until },
                new DirectReceiptEntity { Reference = "run", Operation = id, Until = until },
                new OperatorReceiptEntity { Tenant = tenant, Operation = id, Reference = "run", Until = until });
        await engine.SaveChangesAsync(token);
    }
}
