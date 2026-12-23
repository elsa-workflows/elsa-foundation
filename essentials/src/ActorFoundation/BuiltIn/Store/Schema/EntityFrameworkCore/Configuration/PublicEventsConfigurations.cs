using Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore.Configuration;

internal sealed class PublicEventHostConfiguration : IEntityTypeConfiguration<PublicEventHostEntity>
{
    public void Configure(EntityTypeBuilder<PublicEventHostEntity> b)
    {
        b.ToTable("FoundationPublicEventHost", t =>
        {
            t.HasCheckConstraint("CK_FoundationPublicEventHost_Singleton", "\"Singleton\"");
        });
        b.HasKey(x => x.Singleton);
        b.HasOne<ReferenceIssuerEntity>().WithMany().HasForeignKey(x => x.Singleton).OnDelete(DeleteBehavior.NoAction);
    }
}

internal sealed class EventPublicationConfiguration : IEntityTypeConfiguration<EventPublicationEntity>
{
    public void Configure(EntityTypeBuilder<EventPublicationEntity> b)
    {
        b.ToTable("FoundationPublicEventPublications", t =>
        {
            t.HasCheckConstraint("CK_FoundationPublicEventPublications_Payload", "NOT \"PayloadEscaped\" OR \"Payload\" IS NOT NULL");
        });
        b.HasKey(x => x.Ordinal);
        b.Property(x => x.Ordinal).ValueGeneratedOnAdd();
        b.HasAlternateKey(x => x.Occurrence);
        b.HasIndex(x => new { x.Tenant, x.Key, x.Operation, x.Incarnation }, "IX_FoundationPublicEventPublications_Operation").IsUnique();
        b.HasIndex(x => new { x.Tenant, x.Key, x.Operation }, "IX_FoundationPublicEventPublications_Replay").IsUnique()
            .HasFilter("\"ReceiptUntil\" IS NOT NULL");
        b.HasIndex(x => new { x.Tenant, x.Key, x.Ordinal }, "IX_FoundationPublicEventPublications_Retained");
        b.HasIndex(x => new { x.CleanupAt, x.Ordinal }, "IX_FoundationPublicEventPublications_Cleanup");
    }
}

internal sealed class EventDispatchConfiguration : IEntityTypeConfiguration<EventDispatchEntity>
{
    public void Configure(EntityTypeBuilder<EventDispatchEntity> b)
    {
        b.ToTable("FoundationPublicEventDispatch", t =>
        {
            t.HasCheckConstraint("CK_FoundationPublicEventDispatch_LiveThrough", "(\"LiveThroughInstance\" IS NULL) = (\"LiveThroughWait\" IS NULL)");
            t.HasCheckConstraint("CK_FoundationPublicEventDispatch_Order", "\"LiveComplete\" OR (\"StartThrough\" IS NULL AND NOT \"StartsComplete\")");
            t.HasCheckConstraint("CK_FoundationPublicEventDispatch_Partition", "\"Partition\" >= 0");
            t.HasCheckConstraint("CK_FoundationPublicEventDispatch_Status", "\"Status\" IN (0, 1, 2)");
        });
        b.HasKey(x => x.Occurrence);
        b.HasIndex(x => x.Ticket).IsUnique();
        b.HasOne<EventPublicationEntity>().WithMany().HasForeignKey(x => x.Occurrence).HasPrincipalKey(x => x.Occurrence).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class EventStartWaitConfiguration : IEntityTypeConfiguration<EventStartWaitEntity>
{
    public void Configure(EntityTypeBuilder<EventStartWaitEntity> b)
    {
        b.ToTable("FoundationPublicEventStarts", t =>
        {
            t.HasCheckConstraint("CK_FoundationPublicEventStarts_CatchUp", "\"CatchAfter\" <= \"CatchThrough\"");
        });
        b.HasKey(x => new { x.Tenant, x.Key, x.Wait });
        b.HasIndex(x => new { x.Tenant, x.Key, x.Wait }, "IX_FoundationPublicEventStarts_CatchUp")
            .HasFilter("\"CatchAfter\" < \"CatchThrough\"");
    }
}

internal sealed class EventTargetConfiguration : IEntityTypeConfiguration<EventTargetEntity>
{
    public void Configure(EntityTypeBuilder<EventTargetEntity> b)
    {
        b.ToTable("FoundationPublicEventTargets", t =>
        {
            t.HasCheckConstraint("CK_FoundationPublicEventTargets_Payload", "NOT \"PayloadEscaped\" OR \"Payload\" IS NOT NULL");
        });
        b.HasKey(x => new { x.Tenant, x.Publication, x.Registration });
        b.HasIndex(x => x.Reference).IsUnique();
        b.HasIndex(x => new { x.Tenant, x.Publication, x.Wait }, "IX_FoundationPublicEventTargets_Pending")
            .HasFilter("\"Reference\" IS NULL");
        b.HasOne<RootBirthEntity>().WithMany().HasForeignKey(x => x.Reference).OnDelete(DeleteBehavior.NoAction);
    }
}

internal sealed class EventLiveWaitConfiguration : IEntityTypeConfiguration<EventLiveWaitEntity>
{
    public void Configure(EntityTypeBuilder<EventLiveWaitEntity> b)
    {
        b.ToTable("FoundationPublicEventLiveWaits", t =>
        {
            t.HasCheckConstraint("CK_FoundationPublicEventLiveWaits_CatchUp", "\"CatchAfter\" <= \"CatchThrough\"");
        });
        b.HasKey(x => new { x.Key, x.Instance, x.Wait });
        b.HasIndex(x => new { x.Tenant, x.Key, x.Instance, x.Wait }, "IX_FoundationPublicEventLiveWaits_CatchUp")
            .HasFilter("\"CatchAfter\" < \"CatchThrough\"");
        b.HasOne<SubscriptionEntity>().WithMany().HasForeignKey(x => new { x.Key, x.Instance, x.Wait }).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class EventLiveReceiptConfiguration : IEntityTypeConfiguration<EventLiveReceiptEntity>
{
    public void Configure(EntityTypeBuilder<EventLiveReceiptEntity> b)
    {
        b.ToTable("FoundationPublicEventLiveReceipts");
        b.HasKey(x => new { x.Occurrence, x.Delivery });
        b.HasOne<EventPublicationEntity>().WithMany().HasForeignKey(x => x.Occurrence).HasPrincipalKey(x => x.Occurrence).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class EventHorizonConfiguration : IEntityTypeConfiguration<EventHorizonEntity>
{
    public void Configure(EntityTypeBuilder<EventHorizonEntity> b)
    {
        b.ToTable("FoundationPublicEventHorizons", t =>
        {
            t.HasCheckConstraint("CK_FoundationPublicEventHorizons_Through", "\"Through\" >= 0");
        });
        b.HasKey(x => x.Tenant);
    }
}

internal sealed class AuthoredEventHostConfiguration : IEntityTypeConfiguration<AuthoredEventHostEntity>
{
    public void Configure(EntityTypeBuilder<AuthoredEventHostEntity> b)
    {
        b.ToTable("FoundationAuthoredStandaloneEventHost", t =>
        {
            t.HasCheckConstraint("CK_FoundationAuthoredStandaloneEventHost_Singleton", "\"Singleton\"");
            t.HasCheckConstraint("CK_FoundationAuthoredStandaloneEventHost_Tenant", "length(\"Tenant\") >= 1 AND length(\"Tenant\") <= 64");
        });
        b.HasKey(x => x.Singleton);
        b.HasOne<ReferenceIssuerEntity>().WithMany().HasForeignKey(x => x.Singleton).OnDelete(DeleteBehavior.NoAction);
    }
}

internal sealed class AuthoredEventTransferConfiguration : IEntityTypeConfiguration<AuthoredEventTransferEntity>
{
    public void Configure(EntityTypeBuilder<AuthoredEventTransferEntity> b)
    {
        b.ToTable("FoundationAuthoredStandaloneEventTransfers", t =>
        {
            t.HasCheckConstraint("CK_FoundationAuthoredStandaloneEventTransfers_CommittedAt", "\"CommittedAt\" > 0");
            t.HasCheckConstraint("CK_FoundationAuthoredStandaloneEventTransfers_EventName", "octet_length(\"EventName\") >= 1 AND octet_length(\"EventName\") <= 1024");
            t.HasCheckConstraint("CK_FoundationAuthoredStandaloneEventTransfers_Fingerprint", "length(\"Fingerprint\") = 64");
            t.HasCheckConstraint("CK_FoundationAuthoredStandaloneEventTransfers_Occurrence", "length(\"Occurrence\") = 64");
            t.HasCheckConstraint("CK_FoundationAuthoredStandaloneEventTransfers_Partition", "\"Partition\" >= 0");
            t.HasCheckConstraint("CK_FoundationAuthoredStandaloneEventTransfers_Payload", "octet_length(\"Payload\") <= 16621568");
            t.HasCheckConstraint("CK_FoundationAuthoredStandaloneEventTransfers_PayloadEscaped", "\"PayloadEscaped\" IN (false, true) AND (NOT \"PayloadEscaped\" OR \"Payload\" IS NOT NULL)");
        });
        b.HasKey(x => x.Occurrence);
        b.HasIndex(x => new { x.CommittedAt, x.Occurrence }, "IX_FoundationAuthoredStandaloneEventTransfers_Page");
        b.HasOne<RootBirthEntity>().WithMany().HasForeignKey(x => x.Publisher).OnDelete(DeleteBehavior.NoAction);
    }
}
