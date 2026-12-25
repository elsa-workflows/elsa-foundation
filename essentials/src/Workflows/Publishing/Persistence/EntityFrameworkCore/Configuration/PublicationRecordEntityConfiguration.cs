using Elsa.Workflows.Publishing.Persistence.EntityFrameworkCore.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Elsa.Workflows.Publishing.Persistence.EntityFrameworkCore.Configuration;

public sealed class PublicationRecordEntityConfiguration : IEntityTypeConfiguration<PublicationRecordEntity>
{
    public void Configure(EntityTypeBuilder<PublicationRecordEntity> builder)
    {
        builder.ToTable(PublishingLedgerEfModule.PublicationRecordTableName);
        builder.HasKey(row => row.Id);
        builder.Property(row => row.Id).HasMaxLength(PublishingPolicyEfModule.HashMaximumLength).IsRequired();
        builder.Property(row => row.PublicationId).HasMaxLength(PublishingPolicyEfModule.EncodedIdentityMaximumLength).IsRequired();
        builder.Property(row => row.PublicationIdHash).HasMaxLength(PublishingPolicyEfModule.HashMaximumLength).IsRequired();
        builder.Property(row => row.SlotId).HasMaxLength(PublishingPolicyEfModule.EncodedIdentityMaximumLength).IsRequired();
        builder.Property(row => row.SlotIdHash).HasMaxLength(PublishingPolicyEfModule.HashMaximumLength).IsRequired();
        builder.Property(row => row.SlotName).HasMaxLength(PublishingPolicyEfModule.EncodedIdentityMaximumLength).IsRequired();
        builder.Property(row => row.WorkflowDefinitionId).HasMaxLength(PublishingPolicyEfModule.EncodedIdentityMaximumLength).IsRequired();
        builder.Property(row => row.WorkflowDefinitionVersionId).HasMaxLength(PublishingPolicyEfModule.EncodedIdentityMaximumLength).IsRequired();
        builder.Property(row => row.ArtifactId).HasMaxLength(PublishingPolicyEfModule.EncodedIdentityMaximumLength).IsRequired();
        builder.Property(row => row.SourceReferenceId).HasMaxLength(PublishingPolicyEfModule.EncodedIdentityMaximumLength);
        builder.Property(row => row.ExpectedSlotRevision).IsRequired();
        builder.Property(row => row.RequestFingerprint).HasMaxLength(PublishingPolicyEfModule.EncodedIdentityMaximumLength);
        builder.Property(row => row.Status).HasMaxLength(PublishingPolicyEfModule.EnumMaximumLength).IsRequired();
        builder.Property(row => row.CreatedAtUtcTicks).IsRequired();
        builder.Property(row => row.CreatedAtOffsetMinutes).IsRequired();
        // Failure details come from activation diagnostics, which no contract bounds, so they are kept whole
        // in unindexed text rather than truncated to fit a column.
        builder.Property(row => row.FailureCode);
        builder.Property(row => row.FailureMessage);
        builder.Property(row => row.TenantId).HasMaxLength(PublishingPolicyEfModule.EncodedIdentityMaximumLength);
        builder.Property(row => row.TenantIdHash).HasMaxLength(PublishingPolicyEfModule.HashMaximumLength).IsRequired();
        builder.Property(row => row.Revision).IsConcurrencyToken().IsRequired();
        builder.Property(row => row.SchemaVersion).HasMaxLength(PublishingPolicyEfModule.SchemaVersionMaximumLength).IsRequired();

        // Raw residuals are intentionally excluded: MySQL's composite index budget is provider dependent. The
        // adapter reads a bounded hash candidate set and checks the exact encoded residuals.
        builder.HasIndex(row => new { row.TenantIdHash, row.PublicationIdHash })
            .HasDatabaseName(PublishingLedgerEfModule.PublicationRecordByIdentityIndexName)
            .IsUnique();
        // Slot listing pages by the persisted, unique publication hash; the result is ordered in memory.
        builder.HasIndex(row => new { row.TenantIdHash, row.SlotIdHash, row.PublicationIdHash })
            .HasDatabaseName(PublishingLedgerEfModule.PublicationRecordBySlotIndexName);
    }
}
