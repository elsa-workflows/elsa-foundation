using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
namespace Elsa.Actors.Persistence.Schema.EntityFrameworkCore;

internal sealed class InstanceConfiguration : IEntityTypeConfiguration<InstanceEntity>
{
    public void Configure(EntityTypeBuilder<InstanceEntity> b)
    {
        b.ToTable("elsa_engine_actor", t =>
        {
            t.HasCheckConstraint("CK_elsa_engine_actor_ParkClearing", "(\"ParkClearing\" IS NULL) = (\"ParkCleared\" IS NULL) AND (\"ParkClearing\" IS NULL) = (\"ParkClearingKind\" IS NULL) AND (\"ParkClearing\" IS NULL OR \"Status\" = 2 AND \"ParkAt\" IS NOT NULL AND \"ParkCleared\" > 0 AND \"ParkClearingKind\" IN ('engine.terminate', 'engine.delete'))");
            t.HasCheckConstraint("CK_elsa_engine_actor_ParkRevision", "\"ParkRevision\" > 0");
        });
        b.HasKey(x => x.Id);
        b.Property(x => x.Revision).IsConcurrencyToken();
        b.Property(x => x.Retired).HasDefaultValue(false).ValueGeneratedNever();
        b.HasIndex(x => x.Parent, "IX_elsa_engine_actor_Parent")
            .HasFilter("\"Parent\" IS NOT NULL");
        b.HasIndex(x => x.KeepUntil, "IX_elsa_engine_actor_KeepUntil")
            .HasFilter("\"KeepUntil\" IS NOT NULL");
    }
}

internal sealed class JournalEntryConfiguration : IEntityTypeConfiguration<JournalEntryEntity>
{
    public void Configure(EntityTypeBuilder<JournalEntryEntity> b)
    {
        b.ToTable("elsa_engine_journal", t =>
        {
            t.HasCheckConstraint("CK_elsa_engine_journal_EntryBytes", "\"EntryBytes\" > 0");
            t.HasCheckConstraint("CK_elsa_engine_journal_FirstSequence", "\"FirstSequence\" > 0");
            t.HasCheckConstraint("CK_elsa_engine_journal_LastSequence", "\"LastSequence\" BETWEEN \"FirstSequence\" AND 9007199254740991 AND \"LastSequence\" - \"FirstSequence\" < 2147483647");
        });
        b.HasKey(x => new { x.Partition, x.Position });
        // One row per revision needs no index: a commit writes its row only while it holds the actor at the revision before it.
        b.HasIndex(x => new { x.Partition, x.Actor, x.LastSequence }).IsUnique();
    }
}

internal sealed class MessageConfiguration : IEntityTypeConfiguration<MessageEntity>
{
    public void Configure(EntityTypeBuilder<MessageEntity> b)
    {
        b.ToTable("elsa_engine_message", t =>
        {
            t.HasCheckConstraint("CK_elsa_engine_message_KeptBy", "\"KeptBy\" IS NULL OR (\"KeptBy\" IN (0, 1) AND \"Done\")");
        });
        b.HasKey(x => new { x.Id, x.InboxScope });
        b.Property(x => x.JobGeneration).HasDefaultValue(0L).ValueGeneratedNever();
        b.Property(x => x.EventMatch).IsConcurrencyToken();
        b.Property(x => x.Seq).ValueGeneratedOnAdd();
        b.Property(x => x.Done).IsConcurrencyToken();
        b.HasIndex(x => new { x.Partition, x.Due, x.Seq }, "IX_elsa_engine_message_Partition_Due")
            .HasFilter("NOT \"Done\"");
        b.HasIndex(x => new { x.Partition, x.Target, x.Seq }, "IX_elsa_engine_message_Partition_Target_Seq")
            .HasFilter("NOT \"Done\"");
        b.HasIndex(x => x.KeepUntil, "IX_elsa_engine_message_KeepUntil")
            .HasFilter("\"Done\" AND \"KeptBy\" IS NULL");
        b.HasIndex(x => new { x.Partition, x.Target, x.JobGeneration }, "IX_elsa_engine_message_Jobs")
            .HasFilter("\"InboxScope\" = -7");
        b.HasIndex(x => new { x.Partition, x.Target, x.Id }, "IX_elsa_engine_message_Self")
            .HasFilter("\"InboxScope\" = -5");
        b.HasIndex(x => new { x.Partition, x.Target, x.KeptBy, x.Seq }, "IX_elsa_engine_message_Kept")
            .HasFilter("\"KeptBy\" IS NOT NULL");
    }
}

internal sealed class NodeConfiguration : IEntityTypeConfiguration<NodeEntity>
{
    public void Configure(EntityTypeBuilder<NodeEntity> b)
    {
        b.ToTable("elsa_engine_node");
        b.HasKey(x => x.Id);
        b.Property(x => x.ReadableStoreSchema).HasDefaultValue("").ValueGeneratedNever();
        b.Property(x => x.ReadableMessageProtocol).HasDefaultValue("").ValueGeneratedNever();
        b.Property(x => x.ReadableJournalCodec).HasDefaultValue("").ValueGeneratedNever();
        b.Property(x => x.LeaseUntil).HasDefaultValue(0L).ValueGeneratedNever();
        b.Property(x => x.LagMs).HasDefaultValue(0).ValueGeneratedNever();
    }
}

internal sealed class PartitionConfiguration : IEntityTypeConfiguration<PartitionEntity>
{
    public void Configure(EntityTypeBuilder<PartitionEntity> b)
    {
        b.ToTable("elsa_engine_partition");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.Epoch).IsConcurrencyToken();
        b.Property(x => x.Position).IsConcurrencyToken();
        b.Property(x => x.Backlog).HasDefaultValue(0).ValueGeneratedNever();
    }
}

internal sealed class SubscriptionConfiguration : IEntityTypeConfiguration<SubscriptionEntity>
{
    public void Configure(EntityTypeBuilder<SubscriptionEntity> b)
    {
        b.ToTable("elsa_engine_subscription");
        b.HasKey(x => new { x.Key, x.Actor, x.Wait });
        b.HasIndex(x => x.Actor, "IX_elsa_engine_subscription_Actor");
        b.HasIndex(x => new { x.Key, x.Actor, x.Wait }, "IX_elsa_engine_subscription_CatchUp")
            .HasFilter("\"CatchThrough\" IS NOT NULL");
    }
}

internal sealed class ChildCascadeConfiguration : IEntityTypeConfiguration<ChildCascadeEntity>
{
    public void Configure(EntityTypeBuilder<ChildCascadeEntity> b)
    {
        b.ToTable("elsa_engine_child_cascade", t =>
        {
            t.HasCheckConstraint("CK_elsa_engine_child_cascade_Cursor", "\"Cursor\" > 0");
            t.HasCheckConstraint("CK_elsa_engine_child_cascade_Revision", "\"Revision\" > 0");
        });
        b.HasKey(x => x.Reference);
    }
}

internal sealed class DirectReceiptConfiguration : IEntityTypeConfiguration<DirectReceiptEntity>
{
    public void Configure(EntityTypeBuilder<DirectReceiptEntity> b)
    {
        b.ToTable("elsa_engine_direct_receipt");
        b.HasKey(x => new { x.Reference, x.Operation });
        b.HasIndex(x => x.Until, "IX_elsa_engine_direct_receipt_Until");
    }
}

internal sealed class ExclusiveStartConfiguration : IEntityTypeConfiguration<ExclusiveStartEntity>
{
    public void Configure(EntityTypeBuilder<ExclusiveStartEntity> b)
    {
        b.ToTable("elsa_engine_exclusive_start");
        b.HasKey(x => new { x.Tenant, x.Key });
        b.HasIndex(x => x.Reference, "IX_elsa_engine_exclusive_start_Reference");
    }
}

internal sealed class ReferenceIssuerConfiguration : IEntityTypeConfiguration<ReferenceIssuerEntity>
{
    public void Configure(EntityTypeBuilder<ReferenceIssuerEntity> b)
    {
        b.ToTable("elsa_engine_reference_issuer", t =>
        {
            t.HasCheckConstraint("CK_elsa_engine_reference_issuer_PartitionCount", "\"PartitionCount\" > 0");
            t.HasCheckConstraint("CK_elsa_engine_reference_issuer_Singleton", "\"Singleton\" = true");
        });
        b.HasKey(x => x.Singleton);
    }
}

internal sealed class RootBirthConfiguration : IEntityTypeConfiguration<RootBirthEntity>
{
    public void Configure(EntityTypeBuilder<RootBirthEntity> b)
    {
        b.ToTable("elsa_engine_root", t =>
        {
            t.HasCheckConstraint("CK_elsa_engine_root_FirstRevision", "\"FirstRevision\" > 0");
        });
        b.HasKey(x => x.Reference);
        b.Property(x => x.FirstRevision).HasDefaultValue(1L).ValueGeneratedNever();
        // The run was admitted at this revision. A save that changes it throws.
        b.Property(x => x.FirstRevision).Metadata.SetAfterSaveBehavior(PropertySaveBehavior.Throw);
        b.HasIndex(x => new { x.Actor, x.Creation }).IsUnique();
        b.HasIndex(x => new { x.Tenant, x.Executable }, "IX_elsa_engine_root_Executable")
            .HasFilter("\"Executable\" IS NOT NULL");
    }
}

internal sealed class StartReceiptConfiguration : IEntityTypeConfiguration<StartReceiptEntity>
{
    public void Configure(EntityTypeBuilder<StartReceiptEntity> b)
    {
        b.ToTable("elsa_engine_start_receipt");
        b.HasKey(x => new { x.Tenant, x.Operation });
        b.HasIndex(x => x.Until, "IX_elsa_engine_start_receipt_Until");
    }
}

internal sealed class WorkerAssignmentConfiguration : IEntityTypeConfiguration<WorkerAssignmentEntity>
{
    public void Configure(EntityTypeBuilder<WorkerAssignmentEntity> b)
    {
        b.ToTable("elsa_engine_worker_assignment", t =>
        {
            t.HasCheckConstraint("CK_elsa_engine_worker_assignment_Creation", "\"Creation\" > 0 AND \"OriginCreation\" > 0");
            t.HasCheckConstraint("CK_elsa_engine_worker_assignment_Generation", "\"Generation\" >= 0 AND \"AttemptNumber\" >= 0 AND \"FailedAttempts\" >= 0");
            t.HasCheckConstraint("CK_elsa_engine_worker_assignment_Deadline", "\"Deadline\" > 0");
            t.HasCheckConstraint("CK_elsa_engine_worker_assignment_Slot", "\"Slot\" > 0");
            t.HasCheckConstraint("CK_elsa_engine_worker_assignment_AvailableAt", """
                "AvailableAt" IS NULL OR ("Slot" IS NULL AND "ReceiptUntil" IS NULL)
                """);
            t.HasCheckConstraint("CK_elsa_engine_worker_assignment_Pending", """
                "PendingResult" IS NULL OR ("ReceiptUntil" IS NULL AND "Slot" IS NOT NULL AND "EnteredAt" IS NOT NULL)
                """);
            t.HasCheckConstraint("CK_elsa_engine_worker_assignment_Assignment", """
                ("ReceiptUntil" IS NULL AND "ReceiptResult" IS NULL AND
                  (("Slot" IS NULL AND "Worker" IS NULL AND "Attempt" IS NULL AND "LeaseUntil" IS NULL AND "EnteredAt" IS NULL) OR
                   ("Slot" IS NOT NULL AND "Worker" IS NOT NULL AND "Attempt" IS NOT NULL AND "LeaseUntil" IS NOT NULL AND "AttemptNumber" > 0))) OR
                ("ReceiptUntil" IS NOT NULL AND length("ReceiptResult") = 32 AND "ReceiptResult" IS NOT NULL AND "Slot" IS NULL AND
                  "Worker" IS NOT NULL AND "Attempt" IS NOT NULL AND "LeaseUntil" IS NULL AND "EnteredAt" IS NOT NULL AND "AttemptNumber" > 0)
                """);
        });
        b.HasKey(x => new { x.Tenant, x.Partition, x.Actor, x.Creation, x.Generation });
        b.Property(x => x.AttemptNumber).HasDefaultValue(0);
        b.Property(x => x.FailedAttempts).HasDefaultValue(0);
        b.Property(x => x.Pool).HasDefaultValue(WorkerAssignmentEntity.DefaultPool);
        b.HasIndex(x => new { x.Tenant, x.OriginPartition, x.OriginActor, x.OriginCreation, x.Slot }, "IX_elsa_engine_worker_assignment_OriginSlot")
            .IsUnique().HasFilter("\"Slot\" IS NOT NULL");
        b.HasIndex(x => new { x.Partition, x.Tenant, x.Actor, x.Creation, x.Generation }, "IX_elsa_engine_worker_assignment_PendingResult")
            .HasFilter("\"PendingResult\" IS NOT NULL");
        b.HasIndex(x => new { x.Tenant, x.ReceiptUntil }, "IX_elsa_engine_worker_assignment_ReceiptDue")
            .HasFilter("\"ReceiptUntil\" IS NOT NULL");
        b.HasIndex(x => new { x.Tenant, x.Pool, x.Partition, x.Actor, x.Creation, x.Generation }, "IX_elsa_engine_worker_assignment_Queued")
            .HasFilter("\"Slot\" IS NULL AND \"ReceiptUntil\" IS NULL");
    }
}

internal sealed class OperatorReceiptConfiguration : IEntityTypeConfiguration<OperatorReceiptEntity>
{
    public void Configure(EntityTypeBuilder<OperatorReceiptEntity> b)
    {
        b.ToTable("elsa_engine_operator_receipt");
        b.HasKey(x => new { x.Tenant, x.Operation });
        b.HasIndex(x => x.Until, "IX_elsa_engine_operator_receipt_Until");
    }
}

internal sealed class ParkSkippedEventConfiguration : IEntityTypeConfiguration<ParkSkippedEventEntity>
{
    public void Configure(EntityTypeBuilder<ParkSkippedEventEntity> b)
    {
        b.ToTable("elsa_engine_park_skipped_event");
        b.HasKey(x => new { x.Reference, x.Key, x.Wait, x.Event });
    }
}

internal sealed class RetentionPolicyConfiguration : IEntityTypeConfiguration<RetentionPolicyEntity>
{
    public void Configure(EntityTypeBuilder<RetentionPolicyEntity> b)
    {
        b.ToTable("elsa_engine_retention_policy", t =>
        {
            t.HasCheckConstraint("CK_elsa_engine_retention_policy_ActorType", "length(\"ActorType\") BETWEEN 1 AND 1538");
            t.HasCheckConstraint("CK_elsa_engine_retention_policy_Authentication", "length(\"Authentication\") = 32");
            t.HasCheckConstraint("CK_elsa_engine_retention_policy_CancelledTicks", "\"CancelledTicks\" >= 0");
            t.HasCheckConstraint("CK_elsa_engine_retention_policy_FaultedTicks", "\"FaultedTicks\" >= 0");
            t.HasCheckConstraint("CK_elsa_engine_retention_policy_FinishedTicks", "\"FinishedTicks\" >= 0");
            t.HasCheckConstraint("CK_elsa_engine_retention_policy_Revision", "\"Revision\" > 0");
        });
        b.HasKey(x => x.Tenant);
    }
}

internal sealed class ActorListItemConfiguration : IEntityTypeConfiguration<ActorListItemEntity>
{
    public void Configure(EntityTypeBuilder<ActorListItemEntity> b)
    {
        b.ToTable("elsa_engine_actor_list");
        b.HasKey(x => new { x.Tenant, x.Reference });
        b.Property(x => x.DefinitionKey).HasMaxLength(32);
        b.Property(x => x.CorrelationKey).HasMaxLength(32);
        b.HasIndex(x => new { x.Tenant, x.SortAt, x.Reference }, "IX_elsa_engine_actor_list_Time");
        b.HasIndex(x => new { x.Tenant, x.Status, x.SortAt, x.Reference }, "IX_elsa_engine_actor_list_Status");
        b.HasIndex(x => new { x.Tenant, x.DefinitionKey, x.SortAt, x.Reference }, "IX_elsa_engine_actor_list_Definition");
        b.HasIndex(x => new { x.Tenant, x.CorrelationKey, x.SortAt, x.Reference }, "IX_elsa_engine_actor_list_Correlation")
            .HasFilter("\"CorrelationKey\" IS NOT NULL");
    }
}
