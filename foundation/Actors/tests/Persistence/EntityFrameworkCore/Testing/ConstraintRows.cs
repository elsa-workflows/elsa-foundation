using Elsa.Actors.Persistence.Schema.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace Elsa.Actors.Persistence.EntityFrameworkCore.Testing;

/// <summary>Rows for exercising the installed model's constraints without making mapped entities public.</summary>
public static class ConstraintRows
{
    public static Type[] Expected =>
    [
        typeof(PartitionEntity), typeof(NodeEntity), typeof(InstanceEntity), typeof(MessageEntity), typeof(SubscriptionEntity),
        typeof(JournalEntryEntity), typeof(ActorListItemEntity), typeof(ReferenceIssuerEntity), typeof(RootBirthEntity),
        typeof(StartReceiptEntity), typeof(ExclusiveStartEntity), typeof(DirectReceiptEntity), typeof(ChildCascadeEntity),
        typeof(WorkerAssignmentEntity), typeof(OperatorReceiptEntity), typeof(ParkSkippedEventEntity), typeof(RetentionPolicyEntity)
    ];

    public static string ChangeFirstRevision(DbContext context)
    {
        var birth = context.Attach(new RootBirthEntity { Reference = "run", Tenant = "tenant", Actor = "0/run", Creator = "creator", Fingerprint = "f", FirstRevision = 1 }).Entity;

        birth.FirstRevision = 2;

        return nameof(RootBirthEntity.FirstRevision);
    }

    public static async Task<long> AddMessageAsync(DbContext context, string id)
    {
        var message = context.Add(new MessageEntity { Id = id }).Entity;
        await context.SaveChangesAsync();
        return message.Seq;
    }

    private static int runs;

    public static object Run(string tenant) => new RootBirthEntity() { Reference = $"run-{++runs}", Tenant = tenant, Actor = $"actor-{runs}", FirstRevision = 1 };

    public static object Policy(string tenant, int authentication) =>
        new RetentionPolicyEntity() { Tenant = tenant, ActorType = "type", Authentication = new byte[authentication], Revision = 1 };

    public static object Cascade(string reference, string? jobs, string children = "[1,2]") =>
        new ChildCascadeEntity() { Reference = reference, Revision = 1, Cursor = 1, Children = children, Jobs = jobs };

    public static object Entry(long position, long? sequence) =>
        new JournalEntryEntity() { Position = position, Actor = "actor", FirstSequence = sequence, LastSequence = sequence };

    public static object Job(long creation, int? slot) => new WorkerAssignmentEntity()
    {
        Tenant = "t", Actor = "job", Creation = creation, Deadline = 1, OriginActor = "origin", OriginCreation = 1, Slot = slot,
        Worker = slot is null ? null : "w", Attempt = slot is null ? null : "a", LeaseUntil = slot, AttemptNumber = slot ?? 0
    };

    public static object Finished(long creation, int? slot) => new WorkerAssignmentEntity()
    {
        Tenant = "t", Actor = "job", Creation = creation, Deadline = 1, OriginActor = "origin", OriginCreation = 1, Slot = slot,
        Worker = "w", Attempt = "a", AttemptNumber = 1, EnteredAt = 1, ReceiptUntil = 1, ReceiptResult = new byte[32]
    };
}
