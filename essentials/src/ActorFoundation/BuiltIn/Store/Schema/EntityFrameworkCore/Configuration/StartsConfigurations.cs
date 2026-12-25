using Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore.Configuration;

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
        b.HasOne<PartitionEntity>().WithMany().HasForeignKey(x => x.Partition).OnDelete(DeleteBehavior.NoAction);
    }
}

internal sealed class StartReceiptConfiguration : IEntityTypeConfiguration<StartReceiptEntity>
{
    public void Configure(EntityTypeBuilder<StartReceiptEntity> b)
    {
        b.ToTable("elsa_engine_start_receipt");
        b.HasKey(x => new { x.Tenant, x.Operation });
        b.HasIndex(x => x.Until, "IX_elsa_engine_start_receipt_Until");
        b.HasOne<RootBirthEntity>().WithMany().HasForeignKey(x => x.Reference).OnDelete(DeleteBehavior.NoAction);
    }
}

internal sealed class DirectReceiptConfiguration : IEntityTypeConfiguration<DirectReceiptEntity>
{
    public void Configure(EntityTypeBuilder<DirectReceiptEntity> b)
    {
        b.ToTable("elsa_engine_direct_receipt");
        b.HasKey(x => new { x.Reference, x.Operation });
        b.HasIndex(x => x.Until, "IX_elsa_engine_direct_receipt_Until");
        b.HasOne<RootBirthEntity>().WithMany().HasForeignKey(x => x.Reference).OnDelete(DeleteBehavior.NoAction);
    }
}

internal sealed class KeyBindingConfiguration : IEntityTypeConfiguration<KeyBindingEntity>
{
    public void Configure(EntityTypeBuilder<KeyBindingEntity> b)
    {
        b.ToTable("elsa_engine_key_binding", t =>
        {
            t.HasCheckConstraint("CK_elsa_engine_key_binding_Generation", "\"Generation\" > 0");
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
        b.ToTable("elsa_engine_key_receipt", t =>
        {
            t.HasCheckConstraint("CK_elsa_engine_key_receipt_Generation", "\"Generation\" > 0");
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
        b.ToTable("elsa_engine_prepared_start", t =>
        {
            t.HasCheckConstraint("CK_elsa_engine_prepared_start_Deadline", "\"Deadline\" > 0");
            t.HasCheckConstraint("CK_elsa_engine_prepared_start_Fingerprint", "length(\"Fingerprint\") = 67");
            t.HasCheckConstraint("CK_elsa_engine_prepared_start_FirstRevision", "\"FirstRevision\" > 0");
            t.HasCheckConstraint("CK_elsa_engine_prepared_start_Operation", "length(\"Operation\") = 64");
            t.HasCheckConstraint("CK_elsa_engine_prepared_start_Reference", "length(\"Reference\") = 64");
        });
        b.HasKey(x => x.Reference);
        b.HasIndex(x => new { x.Tenant, x.Deadline, x.Reference }, "IX_elsa_engine_prepared_start_Deadline");
        b.HasOne<PartitionEntity>().WithMany().HasForeignKey(x => x.Partition).OnDelete(DeleteBehavior.NoAction);
    }
}

internal sealed class PreparedWaitReceiptConfiguration : IEntityTypeConfiguration<PreparedWaitReceiptEntity>
{
    public void Configure(EntityTypeBuilder<PreparedWaitReceiptEntity> b)
    {
        b.ToTable("elsa_engine_prepared_wait_receipt", t =>
        {
            t.HasCheckConstraint("CK_elsa_engine_prepared_wait_receipt_Cohort", "length(\"Cohort\") = 64");
            t.HasCheckConstraint("CK_elsa_engine_prepared_wait_receipt_Count", "\"Count\" BETWEEN 0 AND 10000");
            t.HasCheckConstraint("CK_elsa_engine_prepared_wait_receipt_Operation", "length(\"Operation\") = 64");
            t.HasCheckConstraint("CK_elsa_engine_prepared_wait_receipt_Request", "length(\"Request\") = 64");
        });
        b.HasKey(x => new { x.Tenant, x.Operation });
    }
}

internal sealed class RootResponseConfiguration : IEntityTypeConfiguration<RootResponseEntity>
{
    public void Configure(EntityTypeBuilder<RootResponseEntity> b)
    {
        b.ToTable("elsa_engine_root_response", t =>
        {
            t.HasCheckConstraint("CK_elsa_engine_root_response_Payload", "octet_length(\"Payload\") <= 16728064 AND (\"Present\" OR \"Payload\" IS NULL)");
            t.HasCheckConstraint("CK_elsa_engine_root_response_ResponseKey", "length(\"ResponseKey\") = 64");
        });
        b.HasKey(x => x.Reference);
        b.HasOne<RootBirthEntity>().WithMany().HasForeignKey(x => x.Reference).OnDelete(DeleteBehavior.NoAction);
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
        b.HasOne<RootBirthEntity>().WithMany().HasForeignKey(x => x.Reference).OnDelete(DeleteBehavior.NoAction);
    }
}
