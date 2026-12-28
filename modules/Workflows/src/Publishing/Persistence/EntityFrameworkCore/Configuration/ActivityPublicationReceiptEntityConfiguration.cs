using Elsa.Workflows.Publishing.Persistence.EntityFrameworkCore.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Elsa.Workflows.Publishing.Persistence.EntityFrameworkCore.Configuration;

internal sealed class ActivityPublicationReceiptEntityConfiguration : IEntityTypeConfiguration<ActivityPublicationReceiptEntity>
{
    public void Configure(EntityTypeBuilder<ActivityPublicationReceiptEntity> builder)
    {
        builder.ToTable(PublishingLedgerEfModule.ActivityPublicationReceiptTableName);
        builder.HasKey(row => row.Id);
        builder.Property(row => row.Id).HasMaxLength(PublishingPolicyEfModule.HashMaximumLength).IsRequired();
        builder.Property(row => row.ReceiptKeyHash).HasMaxLength(PublishingPolicyEfModule.HashMaximumLength).IsRequired();
        builder.Property(row => row.IdempotencyKey).HasMaxLength(PublishingPolicyEfModule.EncodedIdentityMaximumLength).IsRequired();
        builder.Property(row => row.ReceiptTenantId).HasMaxLength(PublishingPolicyEfModule.EncodedIdentityMaximumLength);
        builder.Property(row => row.Status).HasMaxLength(PublishingPolicyEfModule.EnumMaximumLength).IsRequired();
        builder.Property(row => row.SchemaVersion).HasMaxLength(PublishingPolicyEfModule.SchemaVersionMaximumLength).IsRequired();
        builder.Property(row => row.Content).IsRequired();
        builder.Property(row => row.TenantId).HasMaxLength(PublishingPolicyEfModule.EncodedIdentityMaximumLength);
        builder.Property(row => row.TenantIdHash).HasMaxLength(PublishingPolicyEfModule.HashMaximumLength).IsRequired();

        // Receipts are create-only: the unique scope/receipt-key pair is what makes a racing second create fail.
        builder.HasIndex(row => new { row.TenantIdHash, row.ReceiptKeyHash })
            .HasDatabaseName(PublishingLedgerEfModule.ActivityPublicationReceiptByIdentityIndexName)
            .IsUnique();
    }
}
