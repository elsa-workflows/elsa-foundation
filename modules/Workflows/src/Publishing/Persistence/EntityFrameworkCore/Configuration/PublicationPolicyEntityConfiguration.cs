using Elsa.Workflows.Publishing.Persistence.EntityFrameworkCore.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Elsa.Workflows.Publishing.Persistence.EntityFrameworkCore.Configuration;

internal sealed class PublicationPolicyEntityConfiguration : IEntityTypeConfiguration<PublicationPolicyEntity>
{
    public void Configure(EntityTypeBuilder<PublicationPolicyEntity> builder)
    {
        builder.ToTable(PublishingPolicyEfModule.PolicyTableName);
        builder.HasKey(row => row.Id);
        builder.Property(row => row.Id).HasMaxLength(PublishingPolicyEfModule.HashMaximumLength).IsRequired();
        builder.Property(row => row.PolicyKey).HasMaxLength(PublishingPolicyEfModule.EncodedPolicyKeyMaximumLength).IsRequired();
        builder.Property(row => row.PolicyKeyHash).HasMaxLength(PublishingPolicyEfModule.HashMaximumLength).IsRequired();
        builder.Property(row => row.WorkflowDefinitionId).HasMaxLength(PublishingPolicyEfModule.EncodedIdentityMaximumLength);
        builder.Property(row => row.WorkflowDefinitionIdHash).HasMaxLength(PublishingPolicyEfModule.HashMaximumLength);
        builder.Property(row => row.TenantId).HasMaxLength(PublishingPolicyEfModule.EncodedIdentityMaximumLength);
        builder.Property(row => row.TenantIdHash).HasMaxLength(PublishingPolicyEfModule.HashMaximumLength).IsRequired();
        builder.Property(row => row.DefaultAction).HasMaxLength(PublishingPolicyEfModule.EnumMaximumLength).IsRequired();
        builder.Property(row => row.DefaultSlotName).HasMaxLength(PublishingPolicyEfModule.EncodedIdentityMaximumLength).IsRequired();
        builder.Property(row => row.SchemaVersion).HasMaxLength(PublishingPolicyEfModule.SchemaVersionMaximumLength).IsRequired();
        builder.Property(row => row.Revision).IsConcurrencyToken().IsRequired();
        builder.Property(row => row.UpdatedAtUtcTicks).IsRequired();
        builder.Property(row => row.UpdatedAtOffsetMinutes).IsRequired();

        // Raw residuals are intentionally excluded: MySQL's composite index budget is provider
        // dependent. The adapter performs a bounded hash candidate lookup and exact residual check.
        builder.HasIndex(row => new { row.TenantIdHash, row.PolicyKeyHash })
            .HasDatabaseName(PublishingPolicyEfModule.PolicyByIdentityIndexName)
            .IsUnique();
    }
}
