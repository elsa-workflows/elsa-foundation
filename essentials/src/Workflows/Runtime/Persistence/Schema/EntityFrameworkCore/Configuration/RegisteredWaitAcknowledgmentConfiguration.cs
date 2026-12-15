using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Configuration;

internal sealed class RegisteredWaitAcknowledgmentConfiguration : IEntityTypeConfiguration<RegisteredWaitAcknowledgmentEntity>
{
    public void Configure(EntityTypeBuilder<RegisteredWaitAcknowledgmentEntity> builder)
    {
        builder.ToTable(RuntimeRegisteredWaitAcknowledgmentEfModule.TableName);
        builder.HasKey(row => row.Id);
        builder.Property(row => row.Id).HasMaxLength(64).IsRequired();
        builder.Property(row => row.Tenant).HasMaxLength(64).IsRequired();
        builder.Property(row => row.RunReference).HasMaxLength(64).IsRequired();
        builder.Property(row => row.SchemaVersion).HasMaxLength(32).IsRequired();
        builder.HasIndex(row => new { row.Tenant, row.Id });
        builder.HasIndex(row => new { row.Tenant, row.RunReference });
    }
}
