using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Configuration;

internal sealed class RuntimeExecutableProtectionEntityConfiguration : IEntityTypeConfiguration<RuntimeExecutableProtectionEntity>
{
    public void Configure(EntityTypeBuilder<RuntimeExecutableProtectionEntity> builder)
    {
        builder.ToTable(RuntimeExecutableProtectionEfModule.TableName);
        // Hashes key the row: the full scope and artifact identities are unbounded text, which no provider indexes alike.
        builder.HasKey(row => new { row.ScopeKeyHash, row.ArtifactIdHash });
        builder.Property(row => row.ScopeKeyHash).HasMaxLength(64);
        builder.Property(row => row.ArtifactIdHash).HasMaxLength(64);
        builder.Property(row => row.ScopeKey).IsRequired();
        builder.Property(row => row.ArtifactId).IsRequired();
        builder.Property(row => row.SchemaVersion).HasMaxLength(32).IsRequired();
        builder.Property(row => row.Revision).IsConcurrencyToken();
        builder.HasIndex(row => new { row.ScopeKeyHash, row.ReleasedAtUtcTicks }).HasDatabaseName("IX_ExecutableProtection_Unreleased");
    }
}
