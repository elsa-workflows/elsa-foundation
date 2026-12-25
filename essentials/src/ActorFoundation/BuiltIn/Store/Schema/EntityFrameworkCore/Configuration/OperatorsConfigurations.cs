using Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore.Configuration;

internal sealed class OperatorReceiptConfiguration : IEntityTypeConfiguration<OperatorReceiptEntity>
{
    public void Configure(EntityTypeBuilder<OperatorReceiptEntity> b)
    {
        b.ToTable("elsa_engine_operator_receipt");
        b.HasKey(x => new { x.Tenant, x.Operation });
        b.HasIndex(x => x.Until, "IX_elsa_engine_operator_receipt_Until");
        b.HasOne<RootBirthEntity>().WithMany().HasForeignKey(x => x.Reference).OnDelete(DeleteBehavior.NoAction);
    }
}

internal sealed class ParkSkippedEventConfiguration : IEntityTypeConfiguration<ParkSkippedEventEntity>
{
    public void Configure(EntityTypeBuilder<ParkSkippedEventEntity> b)
    {
        b.ToTable("elsa_engine_park_skipped_event");
        b.HasKey(x => new { x.Reference, x.Key, x.Wait, x.Event });
        b.HasOne<RootBirthEntity>().WithMany().HasForeignKey(x => x.Reference).OnDelete(DeleteBehavior.NoAction);
    }
}

internal sealed class ProtectedTimedJobConfiguration : IEntityTypeConfiguration<ProtectedTimedJobEntity>
{
    public void Configure(EntityTypeBuilder<ProtectedTimedJobEntity> b)
    {
        b.ToTable("elsa_engine_protected_timed_job");
        b.HasKey(x => new { x.Id, x.InboxScope });
        b.HasIndex(x => x.Actor, "IX_elsa_engine_protected_timed_job_Actor");
        b.HasOne<MessageEntity>().WithMany().HasForeignKey(x => new { x.Id, x.InboxScope }).OnDelete(DeleteBehavior.NoAction);
    }
}

internal sealed class RetentionPolicyConfiguration : IEntityTypeConfiguration<RetentionPolicyEntity>
{
    public void Configure(EntityTypeBuilder<RetentionPolicyEntity> b)
    {
        b.ToTable("elsa_engine_retention_policy", t =>
        {
            t.HasCheckConstraint("CK_elsa_engine_retention_policy_ActorType", "length(\"ActorType\") BETWEEN 1 AND 6146");
            t.HasCheckConstraint("CK_elsa_engine_retention_policy_Authentication", "length(\"Authentication\") = 32");
            t.HasCheckConstraint("CK_elsa_engine_retention_policy_CancelledTicks", "\"CancelledTicks\" >= 0");
            t.HasCheckConstraint("CK_elsa_engine_retention_policy_FaultedTicks", "\"FaultedTicks\" >= 0");
            t.HasCheckConstraint("CK_elsa_engine_retention_policy_FinishedTicks", "\"FinishedTicks\" >= 0");
            t.HasCheckConstraint("CK_elsa_engine_retention_policy_Revision", "\"Revision\" > 0");
        });
        b.HasKey(x => x.Tenant);
    }
}
