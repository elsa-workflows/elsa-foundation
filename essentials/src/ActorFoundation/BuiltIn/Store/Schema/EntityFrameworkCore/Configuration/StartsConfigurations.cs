using Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore.Configuration;

internal sealed class ReferenceIssuerConfiguration : IEntityTypeConfiguration<ReferenceIssuerEntity>
{
    public void Configure(EntityTypeBuilder<ReferenceIssuerEntity> b)
    {
        b.ToTable("FoundationRootIssuer", t =>
        {
            t.HasCheckConstraint("CK_FoundationRootIssuer_Partitions", "\"Partitions\" > 0");
            t.HasCheckConstraint("CK_FoundationRootIssuer_Singleton", "\"Singleton\" = true");
        });
        b.HasKey(x => x.Singleton);
    }
}

internal sealed class RootBirthConfiguration : IEntityTypeConfiguration<RootBirthEntity>
{
    public void Configure(EntityTypeBuilder<RootBirthEntity> b)
    {
        b.ToTable("FoundationRootBirths", t =>
        {
            t.HasCheckConstraint("CK_FoundationRootBirths_FirstRevision", "\"FirstRevision\" > 0");
        });
        b.HasKey(x => x.Reference);
        b.Property(x => x.FirstRevision).HasDefaultValue(1L).ValueGeneratedNever();
        // The run was admitted at this revision. A save that changes it throws.
        b.Property(x => x.FirstRevision).Metadata.SetAfterSaveBehavior(PropertySaveBehavior.Throw);
        b.HasIndex(x => new { x.Actor, x.Creation }).IsUnique();
        b.HasIndex(x => new { x.Tenant, x.Executable }, "IX_FoundationRootBirths_Executable")
            .HasFilter("\"Executable\" IS NOT NULL");
        b.HasOne<PartitionEntity>().WithMany().HasForeignKey(x => x.Partition).OnDelete(DeleteBehavior.NoAction);
    }
}

internal sealed class StartReceiptConfiguration : IEntityTypeConfiguration<StartReceiptEntity>
{
    public void Configure(EntityTypeBuilder<StartReceiptEntity> b)
    {
        b.ToTable("FoundationRootReceipts");
        b.HasKey(x => new { x.Tenant, x.Operation });
        b.HasIndex(x => x.Until, "IX_FoundationRootReceipts_Until");
        b.HasOne<RootBirthEntity>().WithMany().HasForeignKey(x => x.Reference).OnDelete(DeleteBehavior.NoAction);
    }
}

internal sealed class DirectReceiptConfiguration : IEntityTypeConfiguration<DirectReceiptEntity>
{
    public void Configure(EntityTypeBuilder<DirectReceiptEntity> b)
    {
        b.ToTable("FoundationDirectReceipts");
        b.HasKey(x => new { x.Reference, x.Operation });
        b.HasIndex(x => x.Until, "IX_FoundationDirectReceipts_Until");
        b.HasOne<RootBirthEntity>().WithMany().HasForeignKey(x => x.Reference).OnDelete(DeleteBehavior.NoAction);
    }
}

internal sealed class KeyBindingConfiguration : IEntityTypeConfiguration<KeyBindingEntity>
{
    public void Configure(EntityTypeBuilder<KeyBindingEntity> b)
    {
        b.ToTable("FoundationKeyBindings", t =>
        {
            t.HasCheckConstraint("CK_FoundationKeyBindings_Generation", "\"Generation\" > 0");
        });
        b.HasKey(x => new { x.Tenant, x.KeyDigest });
        b.HasAlternateKey(x => x.Actor);
        b.HasIndex(x => x.Reference).IsUnique();
        b.HasOne<PartitionEntity>().WithMany().HasForeignKey(x => x.Partition).OnDelete(DeleteBehavior.NoAction);
        b.HasOne<RootBirthEntity>().WithMany().HasForeignKey(x => x.Reference).OnDelete(DeleteBehavior.NoAction);
    }
}

internal sealed class KeyReceiptConfiguration : IEntityTypeConfiguration<KeyReceiptEntity>
{
    public void Configure(EntityTypeBuilder<KeyReceiptEntity> b)
    {
        b.ToTable("FoundationKeyReceipts", t =>
        {
            t.HasCheckConstraint("CK_FoundationKeyReceipts_Generation", "\"Generation\" > 0");
        });
        b.HasKey(x => new { x.Actor, x.Operation });
        b.HasOne<KeyBindingEntity>().WithMany().HasForeignKey(x => x.Actor).HasPrincipalKey(x => x.Actor).OnDelete(DeleteBehavior.NoAction);
        b.HasOne<RootBirthEntity>().WithMany().HasForeignKey(x => x.Reference).OnDelete(DeleteBehavior.NoAction);
    }
}

internal sealed class PreparedStartConfiguration : IEntityTypeConfiguration<PreparedStartEntity>
{
    public void Configure(EntityTypeBuilder<PreparedStartEntity> b)
    {
        b.ToTable("FoundationPreparedRootStarts", t =>
        {
            t.HasCheckConstraint("CK_FoundationPreparedRootStarts_Deadline", "\"Deadline\" > 0");
            t.HasCheckConstraint("CK_FoundationPreparedRootStarts_Fingerprint", "length(\"Fingerprint\") = 67");
            t.HasCheckConstraint("CK_FoundationPreparedRootStarts_FirstRevision", "\"FirstRevision\" > 0");
            t.HasCheckConstraint("CK_FoundationPreparedRootStarts_Operation", "length(\"Operation\") = 64");
            t.HasCheckConstraint("CK_FoundationPreparedRootStarts_Reference", "length(\"Reference\") = 64");
        });
        b.HasKey(x => x.Reference);
        b.HasIndex(x => new { x.Tenant, x.Deadline, x.Reference }, "IX_FoundationPreparedRootStarts_Deadline");
        b.HasOne<PartitionEntity>().WithMany().HasForeignKey(x => x.Partition).OnDelete(DeleteBehavior.NoAction);
    }
}

internal sealed class PreparedWaitReceiptConfiguration : IEntityTypeConfiguration<PreparedWaitReceiptEntity>
{
    public void Configure(EntityTypeBuilder<PreparedWaitReceiptEntity> b)
    {
        b.ToTable("FoundationPreparedWaitReceipts", t =>
        {
            t.HasCheckConstraint("CK_FoundationPreparedWaitReceipts_Cohort", "length(\"Cohort\") = 64");
            t.HasCheckConstraint("CK_FoundationPreparedWaitReceipts_Count", "\"Count\" BETWEEN 0 AND 10000");
            t.HasCheckConstraint("CK_FoundationPreparedWaitReceipts_Operation", "length(\"Operation\") = 64");
            t.HasCheckConstraint("CK_FoundationPreparedWaitReceipts_Request", "length(\"Request\") = 64");
        });
        b.HasKey(x => new { x.Tenant, x.Operation });
    }
}

internal sealed class RootResponseConfiguration : IEntityTypeConfiguration<RootResponseEntity>
{
    public void Configure(EntityTypeBuilder<RootResponseEntity> b)
    {
        b.ToTable("FoundationRootResponses", t =>
        {
            t.HasCheckConstraint("CK_FoundationRootResponses_Payload", "octet_length(\"Payload\") <= 16728064 AND (\"Present\" OR \"Payload\" IS NULL)");
            t.HasCheckConstraint("CK_FoundationRootResponses_ResponseKey", "length(\"ResponseKey\") = 64");
        });
        b.HasKey(x => x.Reference);
        b.HasOne<RootBirthEntity>().WithMany().HasForeignKey(x => x.Reference).OnDelete(DeleteBehavior.NoAction);
    }
}

internal sealed class ChildCascadeConfiguration : IEntityTypeConfiguration<ChildCascadeEntity>
{
    public void Configure(EntityTypeBuilder<ChildCascadeEntity> b)
    {
        b.ToTable("FoundationRootChildCascades", t =>
        {
            t.HasCheckConstraint("CK_FoundationRootChildCascades_Cursor", "\"Cursor\" > 0");
            t.HasCheckConstraint("CK_FoundationRootChildCascades_Revision", "\"Revision\" > 0");
        });
        b.HasKey(x => x.Reference);
        b.HasOne<RootBirthEntity>().WithMany().HasForeignKey(x => x.Reference).OnDelete(DeleteBehavior.NoAction);
    }
}
