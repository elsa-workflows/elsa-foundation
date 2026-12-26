using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Configuration;

internal sealed class RuntimeExecutablePinEntityConfiguration : IEntityTypeConfiguration<RuntimeExecutablePinEntity>
{
    public void Configure(EntityTypeBuilder<RuntimeExecutablePinEntity> builder)
    {
        builder.ToTable(RuntimeExecutablePinEfModule.TableName);
        builder.HasKey(row => row.Id);
        builder.Property(row => row.Id).HasMaxLength(64).IsRequired();
        builder.Property(row => row.ScopeKey).IsRequired();
        builder.Property(row => row.ScopeKeyHash).HasMaxLength(64).IsRequired();
        builder.Property(row => row.Fingerprint).HasMaxLength(64).IsRequired();
        builder.Property(row => row.ArtifactIdHash).HasMaxLength(64).IsRequired();
        builder.Property(row => row.SchemaVersion).HasMaxLength(32).IsRequired();
        builder.HasIndex(row => new { row.ScopeKeyHash, row.ArtifactIdHash }).HasDatabaseName("IX_ExecutablePin_Artifact");
        builder.HasIndex(row => new { row.ScopeKeyHash, row.Id }).HasDatabaseName("IX_ExecutablePin_Open");
        builder.HasIndex(row => new { row.ScopeKeyHash, row.InsertionOrdinal }).HasDatabaseName("IX_ExecutablePin_Scan");
    }
}

internal sealed class RuntimeExecutablePinScanEntityConfiguration : IEntityTypeConfiguration<RuntimeExecutablePinScanEntity>
{
    public void Configure(EntityTypeBuilder<RuntimeExecutablePinScanEntity> builder)
    {
        builder.ToTable("elsa_runtime_executable_pin_scan");
        builder.HasKey(row => row.ScopeKeyHash);
        builder.Property(row => row.ScopeKeyHash).HasMaxLength(64);
        builder.Property(row => row.ScopeKey).IsRequired();
        builder.Property(row => row.SchemaVersion).HasMaxLength(32).IsRequired();
        builder.Property(row => row.LastOrdinal).IsConcurrencyToken();
        builder.Property(row => row.Pass).IsConcurrencyToken();
    }
}
