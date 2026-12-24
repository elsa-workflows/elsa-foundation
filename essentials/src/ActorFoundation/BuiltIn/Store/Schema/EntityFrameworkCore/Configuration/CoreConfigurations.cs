using Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore.Configuration;

internal sealed class StoreVersionConfiguration : IEntityTypeConfiguration<StoreVersionEntity>
{
    public void Configure(EntityTypeBuilder<StoreVersionEntity> b)
    {
        b.ToTable("KernelStoreVersions");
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
        b.ToTable("Partitions");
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
        b.ToTable("Nodes");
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
        b.ToTable("Instances", t =>
        {
            t.HasCheckConstraint("CK_Instances_ParkClearing", "(\"FoundationParkClearing\" IS NULL) = (\"FoundationParkCleared\" IS NULL) AND (\"FoundationParkClearing\" IS NULL) = (\"FoundationParkClearingKind\" IS NULL) AND (\"FoundationParkClearing\" IS NULL OR \"Status\" = 2 AND \"FoundationParkAt\" IS NOT NULL AND \"FoundationParkCleared\" > 0 AND \"FoundationParkClearingKind\" IN ('kernel.terminate', 'kernel.delete'))");
            t.HasCheckConstraint("CK_Instances_ParkGeneration", "\"FoundationParkGeneration\" >= 0");
            t.HasCheckConstraint("CK_Instances_ParkRevision", "\"FoundationParkRevision\" > 0");
        });
        b.HasKey(x => x.Id);
        b.Property(x => x.Revision).IsConcurrencyToken();
        b.Property(x => x.Retired).HasDefaultValue(false).ValueGeneratedNever();
        b.Property(x => x.FoundationParkGeneration).HasDefaultValue(0L).ValueGeneratedNever();
        b.HasOne<RootBirthEntity>().WithMany().HasForeignKey(x => x.FoundationReference).OnDelete(DeleteBehavior.NoAction);
    }
}

internal sealed class MessageConfiguration : IEntityTypeConfiguration<MessageEntity>
{
    public void Configure(EntityTypeBuilder<MessageEntity> b)
    {
        b.ToTable("Messages", t =>
        {
            t.HasCheckConstraint("CK_Messages_KeptBy", "\"FoundationKeptBy\" IS NULL OR (\"FoundationKeptBy\" IN (0, 1) AND \"Done\")");
            t.HasCheckConstraint("CK_Messages_ReleasedBy", "\"FoundationReleasedBy\" IS NULL OR (\"FoundationReleasedBy\" > 0 AND \"InboxScope\" IN (-4, -5))");
        });
        b.HasKey(x => new { x.Id, x.InboxScope });
        b.Property(x => x.JobGeneration).HasDefaultValue(0L).ValueGeneratedNever();
        b.Property(x => x.EventMatch).IsConcurrencyToken();
        b.Property(x => x.Seq).ValueGeneratedOnAdd();
        b.Property(x => x.Done).IsConcurrencyToken();
        b.HasIndex(x => new { x.Partition, x.Due }, "IX_Messages_Partition_Due")
            .HasFilter("NOT \"Done\"");
        b.HasIndex(x => new { x.Partition, x.Seq }, "IX_Messages_Partition_Seq");
        b.HasIndex(x => new { x.Partition, x.Target, x.Seq, x.Id }, "IX_FoundationRootInbox_Pending")
            .HasFilter("\"InboxScope\" = -4 AND \"EventMatch\" IS NULL AND NOT \"Done\"");
        b.HasIndex(x => new { x.Partition, x.Target, x.JobGeneration }, "IX_FoundationRootInbox_RecordedJobResult")
            .HasFilter("\"InboxScope\" = -7 AND \"Kind\" = 'job-finished'");
        b.HasIndex(x => new { x.Partition, x.Target, x.JobGeneration, x.Seq, x.Id }, "IX_FoundationRootInbox_LiveJob")
            .HasFilter("\"InboxScope\" = -7 AND NOT \"Done\" AND \"FoundationKeptBy\" IS NULL");
        b.HasIndex(x => new { x.Partition, x.Target, x.FoundationReleasedBy, x.Seq }, "IX_FoundationRootInbox_Released")
            .HasFilter("\"InboxScope\" IN (-4, -5) AND \"EventMatch\" IS NULL AND NOT \"Done\" AND \"FoundationReleasedBy\" IS NOT NULL");
        b.HasIndex(x => new { x.Partition, x.Target, x.Seq, x.Id }, "IX_FoundationRootInbox_Inspectable")
            .HasFilter("\"InboxScope\" = -4 AND \"EventMatch\" IS NULL AND (NOT \"Done\" OR \"FoundationKeptBy\" IN (0, 1))");
        b.HasIndex(x => new { x.Partition, x.Target, x.Id }, "IX_FoundationRootInbox_ParkTimers")
            .HasFilter("\"InboxScope\" = -5 AND \"EventMatch\" IS NULL AND \"Kind\" = '!foundation-self-timer/1' AND (NOT \"Done\" OR \"FoundationKeptBy\" IS NOT NULL)");
        b.HasIndex(x => new { x.Partition, x.Target, x.Id }, "IX_FoundationRootInbox_TerminalSelf")
            .HasFilter("\"InboxScope\" = -5 AND \"EventMatch\" IS NULL AND \"FoundationKeptBy\" IS NULL");
    }
}

internal sealed class SubscriptionConfiguration : IEntityTypeConfiguration<SubscriptionEntity>
{
    public void Configure(EntityTypeBuilder<SubscriptionEntity> b)
    {
        b.ToTable("Subscriptions");
        b.HasKey(x => new { x.Key, x.Instance, x.Wait });
        b.HasIndex(x => x.Instance, "IX_Subscriptions_Instance");
    }
}

internal sealed class EventConfiguration : IEntityTypeConfiguration<EventEntity>
{
    public void Configure(EntityTypeBuilder<EventEntity> b)
    {
        b.ToTable("Events");
        b.HasKey(x => new { x.Key, x.Id });
        b.HasIndex(x => x.KeepUntil, "IX_Events_KeepUntil");
    }
}

internal sealed class JournalEntryConfiguration : IEntityTypeConfiguration<JournalEntryEntity>
{
    public void Configure(EntityTypeBuilder<JournalEntryEntity> b)
    {
        b.ToTable("Journal");
        b.HasKey(x => new { x.Partition, x.Position });
    }
}

internal sealed class ProjectionConfiguration : IEntityTypeConfiguration<ProjectionEntity>
{
    public void Configure(EntityTypeBuilder<ProjectionEntity> b)
    {
        b.ToTable("Projections");
        b.HasKey(x => x.Partition);
        b.Property(x => x.Partition).ValueGeneratedNever();
    }
}

internal sealed class ActorViewConfiguration : IEntityTypeConfiguration<ActorViewEntity>
{
    public void Configure(EntityTypeBuilder<ActorViewEntity> b)
    {
        b.ToTable("Views");
        b.HasKey(x => x.Instance);
    }
}
