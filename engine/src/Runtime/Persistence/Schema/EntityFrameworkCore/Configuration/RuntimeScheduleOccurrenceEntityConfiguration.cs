using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Configuration;

internal sealed class RuntimeScheduleOccurrenceEntityConfiguration : IEntityTypeConfiguration<RuntimeScheduleOccurrenceEntity>
{
    public void Configure(EntityTypeBuilder<RuntimeScheduleOccurrenceEntity> builder)
    {
        builder.ToTable(RuntimeScheduleOccurrenceEfModule.TableName);
        builder.HasKey(row => row.Id);
        builder.Property(row => row.Id).HasMaxLength(64).IsRequired();
        builder.Property(row => row.ScopeKey).IsRequired();
        builder.Property(row => row.ScopeKeyHash).HasMaxLength(64).IsRequired();
        builder.Property(row => row.TenantKey).IsRequired();
        builder.Property(row => row.TenantKeyHash).HasMaxLength(64).IsRequired();
        builder.Property(row => row.ArtifactId).HasMaxLength(RuntimeArtifactEfModule.IdentityProjectionMaximumLength).IsRequired();
        builder.Property(row => row.ContentJson).IsRequired();
        builder.Property(row => row.SchemaVersion).HasMaxLength(32).IsRequired();
        builder.Property(row => row.Revision).IsConcurrencyToken();
        builder.Property(row => row.ActorReference).HasMaxLength(64);

        builder.HasIndex(row => new { row.ScopeKeyHash, row.TenantKeyHash, row.ActorReference, row.AcceptedAtUtcTicks, row.Id })
            .HasDatabaseName("IX_ScheduleOccurrence_Pending");
        builder.HasIndex(row => new { row.ScopeKeyHash, row.RetiredAtUtcTicks, row.ArtifactId })
            .HasDatabaseName("IX_ScheduleOccurrence_ArtifactPin");
        builder.HasIndex(row => new { row.ScopeKeyHash, row.TenantKeyHash, row.RetiredAtUtcTicks, row.AcceptedAtUtcTicks, row.Id })
            .HasDatabaseName("IX_ScheduleOccurrence_Open");
    }
}
