using Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore.Configuration;

internal sealed class EventStartSlotConfiguration : IEntityTypeConfiguration<EventStartSlotEntity>
{
    public void Configure(EntityTypeBuilder<EventStartSlotEntity> b)
    {
        b.ToTable("elsa_engine_event_start_slot", t =>
        {
            t.HasCheckConstraint("CK_elsa_engine_event_start_slot_Revision", "\"Revision\" > 0");
        });
        b.HasKey(x => new { x.Tenant, x.Slot });
    }
}

internal sealed class EventStartRegistrationConfiguration : IEntityTypeConfiguration<EventStartRegistrationEntity>
{
    public void Configure(EntityTypeBuilder<EventStartRegistrationEntity> b)
    {
        b.ToTable("elsa_engine_event_start_registration");
        b.HasKey(x => new { x.Tenant, x.Slot, x.Node });
        b.HasIndex(x => new { x.Tenant, x.Key, x.Slot, x.Node }, "IX_elsa_engine_event_start_registration_Match");
        b.HasOne<EventStartSlotEntity>().WithMany().HasForeignKey(x => new { x.Tenant, x.Slot }).OnDelete(DeleteBehavior.NoAction);
    }
}

internal sealed class EventStartTargetConfiguration : IEntityTypeConfiguration<EventStartTargetEntity>
{
    public void Configure(EntityTypeBuilder<EventStartTargetEntity> b)
    {
        b.ToTable("elsa_engine_event_start_target", t =>
        {
            t.HasCheckConstraint("CK_elsa_engine_event_start_target_Ordinal", "\"Ordinal\" > 0");
            t.HasCheckConstraint("CK_elsa_engine_event_start_target_ReceiptUntil", "\"ReceiptUntil\" >= 0");
            t.HasCheckConstraint("CK_elsa_engine_event_start_target_Revision", "\"Revision\" > 0");
            t.HasCheckConstraint("CK_elsa_engine_event_start_target_State", "(\"Reference\" IS NULL AND \"Authority\" IS NOT NULL AND \"Intent\" IS NULL AND \"BirthFingerprint\" IS NULL) OR (\"Reference\" IS NOT NULL AND \"Authority\" IS NULL AND \"Payload\" IS NULL AND \"Intent\" IS NOT NULL AND \"BirthFingerprint\" IS NOT NULL)");
        });
        b.HasKey(x => x.Ordinal);
        b.Property(x => x.Ordinal).ValueGeneratedOnAdd();
        b.Property(x => x.Id).IsRequired();
        b.HasIndex(x => new { x.Tenant, x.Id }).IsUnique();
        b.HasIndex(x => x.Reference).IsUnique();
        b.HasIndex(x => new { x.Tenant, x.Id }, "IX_elsa_engine_event_start_target_Pending")
            .HasFilter("\"Reference\" IS NULL");
        b.HasIndex(x => new { x.Tenant, x.Slot, x.Revision }, "IX_elsa_engine_event_start_target_SlotPending")
            .HasFilter("\"Reference\" IS NULL");
        b.HasIndex(x => new { x.Tenant, x.ReceiptUntil, x.Id }, "IX_elsa_engine_event_start_target_Receipt")
            .HasFilter("\"Reference\" IS NOT NULL");
        b.HasIndex(x => new { x.Tenant, x.Ordinal }, "IX_elsa_engine_event_start_target_Scan")
            .HasFilter("\"Reference\" IS NULL");
        b.HasOne<RootBirthEntity>().WithMany().HasForeignKey(x => x.Reference).OnDelete(DeleteBehavior.NoAction);
    }
}

internal sealed class PagedEventStartConfiguration : IEntityTypeConfiguration<PagedEventStartEntity>
{
    public void Configure(EntityTypeBuilder<PagedEventStartEntity> b)
    {
        b.ToTable("elsa_engine_event_start_page", t =>
        {
            t.HasCheckConstraint("CK_elsa_engine_event_start_page_Revision", "\"Revision\" > 0");
        });
        b.HasKey(x => new { x.Occurrence, x.Slot, x.Node });
        b.HasIndex(x => new { x.Tenant, x.Slot, x.Revision }, "IX_elsa_engine_event_start_page_Slot");
    }
}
