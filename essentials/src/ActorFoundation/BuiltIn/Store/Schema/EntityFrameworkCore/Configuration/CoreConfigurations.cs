using Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore.Configuration;

internal sealed class StoreVersionConfiguration : IEntityTypeConfiguration<StoreVersionEntity>
{
    public void Configure(EntityTypeBuilder<StoreVersionEntity> b)
    {
        b.ToTable("elsa_engine_store_version");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.HasData(Version(1));
    }

    internal static StoreVersionEntity Version(int id) => new()
    {
        Id = id,
        StoreSchema = ActorFoundationEfModule.StoreSchema,
        MessageProtocol = ActorFoundationEfModule.MessageProtocol,
        JournalCodec = ActorFoundationEfModule.JournalCodec
    };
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
    }
}

internal sealed class InstanceConfiguration : IEntityTypeConfiguration<InstanceEntity>
{
    public void Configure(EntityTypeBuilder<InstanceEntity> b)
    {
        b.ToTable("elsa_engine_actor", t =>
        {
            t.HasCheckConstraint("CK_elsa_engine_actor_ParkClearing", "(\"ParkClearing\" IS NULL) = (\"ParkCleared\" IS NULL) AND (\"ParkClearing\" IS NULL) = (\"ParkClearingKind\" IS NULL) AND (\"ParkClearing\" IS NULL OR \"Status\" = 2 AND \"ParkAt\" IS NOT NULL AND \"ParkCleared\" > 0 AND \"ParkClearingKind\" IN ('kernel.terminate', 'kernel.delete'))");
            t.HasCheckConstraint("CK_elsa_engine_actor_ParkGeneration", "\"ParkGeneration\" >= 0");
            t.HasCheckConstraint("CK_elsa_engine_actor_ParkRevision", "\"ParkRevision\" > 0");
        });
        b.HasKey(x => x.Id);
        b.Property(x => x.Revision).IsConcurrencyToken();
        b.Property(x => x.Retired).HasDefaultValue(false).ValueGeneratedNever();
        b.Property(x => x.ParkGeneration).HasDefaultValue(0L).ValueGeneratedNever();
        b.HasIndex(x => x.Parent, "IX_elsa_engine_actor_Parent")
            .HasFilter("\"Parent\" IS NOT NULL");
        b.HasIndex(x => x.KeepUntil, "IX_elsa_engine_actor_KeepUntil")
            .HasFilter("\"KeepUntil\" IS NOT NULL");
    }
}

internal sealed class MessageConfiguration : IEntityTypeConfiguration<MessageEntity>
{
    public void Configure(EntityTypeBuilder<MessageEntity> b)
    {
        b.ToTable("elsa_engine_message", t =>
        {
            t.HasCheckConstraint("CK_elsa_engine_message_KeptBy", "\"KeptBy\" IS NULL OR (\"KeptBy\" IN (0, 1) AND \"Done\")");
            t.HasCheckConstraint("CK_elsa_engine_message_ReleasedBy", "\"ReleasedBy\" IS NULL OR (\"ReleasedBy\" > 0 AND \"InboxScope\" IN (-4, -5))");
        });
        b.HasKey(x => new { x.Id, x.InboxScope });
        b.Property(x => x.JobGeneration).HasDefaultValue(0L).ValueGeneratedNever();
        b.Property(x => x.EventMatch).IsConcurrencyToken();
        b.Property(x => x.Seq).ValueGeneratedOnAdd();
        b.Property(x => x.Done).IsConcurrencyToken();
        b.HasIndex(x => new { x.Partition, x.Due }, "IX_elsa_engine_message_Partition_Due")
            .HasFilter("NOT \"Done\"");
        b.HasIndex(x => new { x.Partition, x.Target, x.Seq }, "IX_elsa_engine_message_Partition_Target_Seq")
            .HasFilter("NOT \"Done\"");
        b.HasIndex(x => x.KeepUntil, "IX_elsa_engine_message_KeepUntil")
            .HasFilter("\"Done\" AND \"KeptBy\" IS NULL");
        b.HasIndex(x => new { x.Partition, x.Target, x.JobGeneration }, "IX_elsa_engine_message_Jobs")
            .HasFilter("\"InboxScope\" = -7");
        b.HasIndex(x => new { x.Partition, x.Target, x.Id }, "IX_elsa_engine_message_Self")
            .HasFilter("\"InboxScope\" = -5");
        b.HasIndex(x => new { x.Partition, x.Target, x.ReleasedBy, x.Seq }, "IX_elsa_engine_message_Released")
            .HasFilter("\"ReleasedBy\" IS NOT NULL AND NOT \"Done\"");
        b.HasIndex(x => new { x.Partition, x.Target, x.KeptBy, x.Seq }, "IX_elsa_engine_message_Kept")
            .HasFilter("\"KeptBy\" IS NOT NULL");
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
