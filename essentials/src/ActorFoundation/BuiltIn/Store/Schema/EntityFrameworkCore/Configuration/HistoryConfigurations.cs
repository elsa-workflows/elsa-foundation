using Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore.Configuration;

internal sealed class ActorListItemConfiguration : IEntityTypeConfiguration<ActorListItemEntity>
{
    public void Configure(EntityTypeBuilder<ActorListItemEntity> b)
    {
        b.ToTable("elsa_engine_actor_list");
        b.HasKey(x => new { x.Tenant, x.Reference });
        b.Property(x => x.DefinitionKey).HasMaxLength(32);
        b.Property(x => x.CorrelationKey).HasMaxLength(32);
        b.HasIndex(x => new { x.Tenant, x.SortAt, x.Reference }, "IX_elsa_engine_actor_list_Time");
        b.HasIndex(x => new { x.Tenant, x.Status, x.SortAt, x.Reference }, "IX_elsa_engine_actor_list_Status");
        b.HasIndex(x => new { x.Tenant, x.DefinitionKey, x.SortAt, x.Reference }, "IX_elsa_engine_actor_list_Definition");
        b.HasIndex(x => new { x.Tenant, x.CorrelationKey, x.SortAt, x.Reference }, "IX_elsa_engine_actor_list_Correlation")
            .HasFilter("\"CorrelationKey\" IS NOT NULL");
    }
}

internal sealed class TerminalOutputConfiguration : IEntityTypeConfiguration<TerminalOutputEntity>
{
    public void Configure(EntityTypeBuilder<TerminalOutputEntity> b)
    {
        b.ToTable("elsa_engine_workflow_output", t =>
        {
            t.HasCheckConstraint("CK_elsa_engine_workflow_output_Names", "octet_length(\"Names\") <= 16752640");
            t.HasCheckConstraint("CK_elsa_engine_workflow_output_Output", "octet_length(\"Output\") <= 16752640");
            t.HasCheckConstraint("CK_elsa_engine_workflow_output_Revision", "\"Revision\" > 0");
        });
        b.HasKey(x => new { x.Tenant, x.Reference });
    }
}

internal sealed class RecordedValueConfiguration : IEntityTypeConfiguration<RecordedValueEntity>
{
    public void Configure(EntityTypeBuilder<RecordedValueEntity> b)
    {
        b.ToTable("elsa_engine_recorded_value", t =>
        {
            t.HasCheckConstraint("CK_elsa_engine_recorded_value_Ordinal", "\"Ordinal\" > 0");
            t.HasCheckConstraint("CK_elsa_engine_recorded_value_Revision", "\"Revision\" > 0");
        });
        b.HasKey(x => new { x.Tenant, x.Reference, x.Revision, x.Ordinal });
        b.HasIndex(x => new { x.Tenant, x.ExpiresAt }, "IX_elsa_engine_recorded_value_Expiry").HasFilter("\"ExpiresAt\" IS NOT NULL");
    }
}

internal sealed class RecordedValueReadConfiguration : IEntityTypeConfiguration<RecordedValueReadEntity>
{
    public void Configure(EntityTypeBuilder<RecordedValueReadEntity> b)
    {
        b.ToTable("elsa_engine_recorded_value_read");
        b.HasKey(x => x.Id);
        b.HasIndex(x => new { x.Tenant, x.Reference, x.Revision, x.Ordinal }, "IX_elsa_engine_recorded_value_read_Value");
    }
}

internal sealed class PlaybackActivityConfiguration : IEntityTypeConfiguration<PlaybackActivityEntity>
{
    public void Configure(EntityTypeBuilder<PlaybackActivityEntity> b)
    {
        b.ToTable("elsa_engine_playback_activity", t =>
        {
            t.HasCheckConstraint("CK_elsa_engine_playback_activity_CommitOrdinal", "\"CommitOrdinal\" >= 0");
            t.HasCheckConstraint("CK_elsa_engine_playback_activity_Ordinal", "\"Ordinal\" >= 0");
            t.HasCheckConstraint("CK_elsa_engine_playback_activity_Revision", "\"Revision\" > 0");
            t.HasCheckConstraint("CK_elsa_engine_playback_activity_Sequence", "\"Sequence\" > 0");
        });
        b.HasKey(x => new { x.Partition, x.Actor, x.Activity });
        b.HasIndex(x => new { x.Partition, x.Actor, x.Ordinal }).IsUnique();
        b.HasIndex(x => new { x.Partition, x.Actor, x.Sequence }).IsUnique();
    }
}

internal sealed class PlaybackScopeConfiguration : IEntityTypeConfiguration<PlaybackScopeEntity>
{
    public void Configure(EntityTypeBuilder<PlaybackScopeEntity> b)
    {
        b.ToTable("elsa_engine_playback_scope", t =>
        {
            t.HasCheckConstraint("CK_elsa_engine_playback_scope_Ordinal", "\"Ordinal\" > 0");
            t.HasCheckConstraint("CK_elsa_engine_playback_scope_Sequence", "\"Sequence\" > 0");
        });
        b.HasKey(x => new { x.Partition, x.Actor, x.Scope, x.Sequence });
        b.HasIndex(x => new { x.Partition, x.Actor, x.Scope, x.Ordinal }).IsUnique();
    }
}

internal sealed class PlaybackGapConfiguration : IEntityTypeConfiguration<PlaybackGapEntity>
{
    public void Configure(EntityTypeBuilder<PlaybackGapEntity> b)
    {
        b.ToTable("elsa_engine_playback_gap", t =>
        {
            t.HasCheckConstraint("CK_elsa_engine_playback_gap_Sequence", "\"Sequence\" > 0");
        });
        b.HasKey(x => new { x.Partition, x.Actor, x.Sequence });
    }
}
