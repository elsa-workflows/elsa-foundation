using Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore.Configuration;

internal sealed class ActorListItemConfiguration : IEntityTypeConfiguration<ActorListItemEntity>
{
    public void Configure(EntityTypeBuilder<ActorListItemEntity> b)
    {
        b.ToTable("FoundationActorList");
        b.HasKey(x => new { x.Tenant, x.Reference });
        b.HasIndex(x => new { x.Tenant, x.Reference }, "IX_FoundationActorList_Parked")
            .HasFilter("\"ParkAt\" IS NOT NULL");
        b.Property(x => x.DefinitionKey).HasMaxLength(32);
        b.Property(x => x.CorrelationKey).HasMaxLength(32);
        b.HasIndex(x => new { x.Tenant, x.SortAt, x.Reference }, "IX_FoundationActorList_Time");
        b.HasIndex(x => new { x.Tenant, x.Status, x.SortAt, x.Reference }, "IX_FoundationActorList_Status");
        b.HasIndex(x => new { x.Tenant, x.DefinitionKey, x.SortAt, x.Reference }, "IX_FoundationActorList_Definition");
        b.HasIndex(x => new { x.Tenant, x.CorrelationKey, x.SortAt, x.Reference }, "IX_FoundationActorList_Correlation")
            .HasFilter("\"CorrelationKey\" IS NOT NULL");
    }
}

internal sealed class WorkflowHistoryConfiguration : IEntityTypeConfiguration<WorkflowHistoryEntity>
{
    public void Configure(EntityTypeBuilder<WorkflowHistoryEntity> b)
    {
        b.ToTable("FoundationWorkflowHistory", t =>
        {
            t.HasCheckConstraint("CK_FoundationWorkflowHistory_Revision", "\"Revision\" > 0");
        });
        b.HasKey(x => new { x.Tenant, x.Reference });
        b.HasIndex(x => new { x.Tenant, x.UpdatedAt, x.Reference }, "IX_FoundationWorkflowHistory_Chronology").IsDescending(false, true, false);
    }
}

internal sealed class TerminalOutputConfiguration : IEntityTypeConfiguration<TerminalOutputEntity>
{
    public void Configure(EntityTypeBuilder<TerminalOutputEntity> b)
    {
        b.ToTable("FoundationWorkflowTerminalOutputs", t =>
        {
            t.HasCheckConstraint("CK_FoundationWorkflowTerminalOutputs_Names", "octet_length(\"Names\") <= 16752640");
            t.HasCheckConstraint("CK_FoundationWorkflowTerminalOutputs_Output", "octet_length(\"Output\") <= 16752640");
            t.HasCheckConstraint("CK_FoundationWorkflowTerminalOutputs_Revision", "\"Revision\" > 0");
        });
        b.HasKey(x => new { x.Tenant, x.Reference });
        b.HasOne<WorkflowHistoryEntity>().WithMany().HasForeignKey(x => new { x.Tenant, x.Reference }).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class AssignmentOccurrenceConfiguration : IEntityTypeConfiguration<AssignmentOccurrenceEntity>
{
    public void Configure(EntityTypeBuilder<AssignmentOccurrenceEntity> b)
    {
        b.ToTable("FoundationAssignmentOccurrences", t =>
        {
            t.HasCheckConstraint("CK_FoundationAssignmentOccurrences_Disposition", "\"Disposition\" BETWEEN 0 AND 3");
            t.HasCheckConstraint("CK_FoundationAssignmentOccurrences_Ordinal", "\"Ordinal\" > 0");
            t.HasCheckConstraint("CK_FoundationAssignmentOccurrences_Revision", "\"Revision\" > 0");
        });
        b.HasKey(x => new { x.Tenant, x.Reference, x.Revision, x.Ordinal });
        b.HasOne<WorkflowHistoryEntity>().WithMany().HasForeignKey(x => new { x.Tenant, x.Reference }).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class AssignmentPayloadConfiguration : IEntityTypeConfiguration<AssignmentPayloadEntity>
{
    public void Configure(EntityTypeBuilder<AssignmentPayloadEntity> b)
    {
        b.ToTable("FoundationAssignmentPayloads");
        b.HasKey(x => new { x.Tenant, x.Reference, x.Revision, x.Ordinal });
        b.HasIndex(x => new { x.Tenant, x.ExpiresAt, x.Reference, x.Revision, x.Ordinal }, "IX_FoundationAssignmentPayloads_Expiry");
        b.HasOne<AssignmentOccurrenceEntity>().WithMany().HasForeignKey(x => new { x.Tenant, x.Reference, x.Revision, x.Ordinal }).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class AssignmentPayloadReadConfiguration : IEntityTypeConfiguration<AssignmentPayloadReadEntity>
{
    public void Configure(EntityTypeBuilder<AssignmentPayloadReadEntity> b)
    {
        b.ToTable("FoundationAssignmentPayloadReads");
        b.HasKey(x => x.Id);
        b.HasIndex(x => new { x.Tenant, x.Reference, x.Revision, x.Ordinal }, "IX_FoundationAssignmentPayloadReads_Occurrence");
        b.HasOne<AssignmentOccurrenceEntity>().WithMany().HasForeignKey(x => new { x.Tenant, x.Reference, x.Revision, x.Ordinal }).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class SequencedJournalEntryConfiguration : IEntityTypeConfiguration<SequencedJournalEntryEntity>
{
    public void Configure(EntityTypeBuilder<SequencedJournalEntryEntity> b)
    {
        b.ToTable("FoundationSequencedJournal", t =>
        {
            t.HasCheckConstraint("CK_FoundationSequencedJournal_EntryBytes", "\"EntryBytes\" > 0");
            t.HasCheckConstraint("CK_FoundationSequencedJournal_FirstSequence", "\"FirstSequence\" > 0");
            t.HasCheckConstraint("CK_FoundationSequencedJournal_LastSequence", "\"LastSequence\" BETWEEN \"FirstSequence\" AND 9007199254740991 AND \"LastSequence\" - \"FirstSequence\" < 2147483647");
            t.HasCheckConstraint("CK_FoundationSequencedJournal_Revision", "\"Revision\" > 0");
        });
        b.HasKey(x => new { x.Partition, x.Actor, x.LastSequence });
        b.HasAlternateKey(x => new { x.Partition, x.Position });
        b.HasIndex(x => new { x.Partition, x.Actor, x.Revision }).IsUnique();
        b.HasOne<JournalEntryEntity>().WithMany().HasForeignKey(x => new { x.Partition, x.Position }).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class PlaybackActivityConfiguration : IEntityTypeConfiguration<PlaybackActivityEntity>
{
    public void Configure(EntityTypeBuilder<PlaybackActivityEntity> b)
    {
        b.ToTable("FoundationJournalPlayback", t =>
        {
            t.HasCheckConstraint("CK_FoundationJournalPlayback_CommitOrdinal", "\"CommitOrdinal\" >= 0");
            t.HasCheckConstraint("CK_FoundationJournalPlayback_Ordinal", "\"Ordinal\" >= 0");
            t.HasCheckConstraint("CK_FoundationJournalPlayback_Revision", "\"Revision\" > 0");
            t.HasCheckConstraint("CK_FoundationJournalPlayback_Sequence", "\"Sequence\" > 0");
        });
        b.HasKey(x => new { x.Partition, x.Actor, x.Activity });
        b.HasIndex(x => new { x.Partition, x.Actor, x.Ordinal }).IsUnique();
        b.HasIndex(x => new { x.Partition, x.Actor, x.Sequence }).IsUnique();
        b.HasIndex(x => new { x.Partition, x.Position }, "kernel_playback_commit");
        b.HasOne<SequencedJournalEntryEntity>().WithMany().HasForeignKey(x => new { x.Partition, x.Position }).HasPrincipalKey(x => new { x.Partition, x.Position }).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class PlaybackScopeConfiguration : IEntityTypeConfiguration<PlaybackScopeEntity>
{
    public void Configure(EntityTypeBuilder<PlaybackScopeEntity> b)
    {
        b.ToTable("FoundationJournalPlaybackScopes", t =>
        {
            t.HasCheckConstraint("CK_FoundationJournalPlaybackScopes_Known", "\"Known\" = 1 OR (\"Known\" = 0 AND \"Scope\" = \"Activity\")");
            t.HasCheckConstraint("CK_FoundationJournalPlaybackScopes_Ordinal", "\"Ordinal\" >= 0");
            t.HasCheckConstraint("CK_FoundationJournalPlaybackScopes_Sequence", "\"Sequence\" > 0");
        });
        b.HasKey(x => new { x.Partition, x.Actor, x.Scope, x.Activity });
        b.HasIndex(x => new { x.Partition, x.Actor, x.Scope, x.Ordinal }, "kernel_playback_scope_rank").IsUnique();
        b.HasIndex(x => new { x.Partition, x.Actor, x.Scope, x.Sequence }, "kernel_playback_scope_sequence").IsUnique();
        b.HasIndex(x => new { x.Partition, x.Actor, x.Activity }, "kernel_playback_scope_member");
        b.HasIndex(x => new { x.Partition, x.Actor, x.Sequence }, "kernel_playback_scope_unknown")
            .HasFilter("\"Known\" = 0");
        b.HasOne<PlaybackActivityEntity>().WithMany().HasForeignKey(x => new { x.Partition, x.Actor, x.Activity }).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class PlaybackGapConfiguration : IEntityTypeConfiguration<PlaybackGapEntity>
{
    public void Configure(EntityTypeBuilder<PlaybackGapEntity> b)
    {
        b.ToTable("FoundationJournalPlaybackInvalid", t =>
        {
            t.HasCheckConstraint("CK_FoundationJournalPlaybackInvalid_Sequence", "\"Sequence\" > 0");
        });
        b.HasKey(x => new { x.Partition, x.Actor, x.Sequence });
        b.HasIndex(x => new { x.Partition, x.Position }).IsUnique();
        b.HasOne<SequencedJournalEntryEntity>().WithMany().HasForeignKey(x => new { x.Partition, x.Position }).HasPrincipalKey(x => new { x.Partition, x.Position }).OnDelete(DeleteBehavior.Cascade);
    }
}
