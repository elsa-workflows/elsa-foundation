using Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore.Configuration;

internal sealed class OperatorReceiptConfiguration : IEntityTypeConfiguration<OperatorReceiptEntity>
{
    public void Configure(EntityTypeBuilder<OperatorReceiptEntity> b)
    {
        b.ToTable("FoundationOperatorReceipts");
        b.HasKey(x => new { x.Tenant, x.Operation });
        b.HasIndex(x => x.Until, "IX_FoundationOperatorReceipts_Until");
        b.HasOne<RootBirthEntity>().WithMany().HasForeignKey(x => x.Reference).OnDelete(DeleteBehavior.NoAction);
    }
}

internal sealed class ParkSkippedEventConfiguration : IEntityTypeConfiguration<ParkSkippedEventEntity>
{
    public void Configure(EntityTypeBuilder<ParkSkippedEventEntity> b)
    {
        b.ToTable("FoundationParkSkippedEvents");
        b.HasKey(x => new { x.Reference, x.Key, x.Wait, x.Event });
        b.HasOne<RootBirthEntity>().WithMany().HasForeignKey(x => x.Reference).OnDelete(DeleteBehavior.NoAction);
    }
}

internal sealed class ProtectedTimedJobConfiguration : IEntityTypeConfiguration<ProtectedTimedJobEntity>
{
    public void Configure(EntityTypeBuilder<ProtectedTimedJobEntity> b)
    {
        b.ToTable("FoundationProtectedTimedJobs");
        b.HasKey(x => new { x.Id, x.InboxScope });
        b.HasIndex(x => x.Actor, "IX_FoundationProtectedTimedJobs_Actor");
        b.HasOne<MessageEntity>().WithMany().HasForeignKey(x => new { x.Id, x.InboxScope }).OnDelete(DeleteBehavior.NoAction);
    }
}

internal sealed class RetentionPolicyConfiguration : IEntityTypeConfiguration<RetentionPolicyEntity>
{
    public void Configure(EntityTypeBuilder<RetentionPolicyEntity> b)
    {
        b.ToTable("FoundationRetentionPolicies", t =>
        {
            t.HasCheckConstraint("CK_FoundationRetentionPolicies_ActorType", "length(\"ActorType\") >= 1 AND length(\"ActorType\") <= 6146");
            t.HasCheckConstraint("CK_FoundationRetentionPolicies_Authentication", "length(\"Authentication\") = 32");
            t.HasCheckConstraint("CK_FoundationRetentionPolicies_CancelledTicks", "\"CancelledTicks\" >= 0");
            t.HasCheckConstraint("CK_FoundationRetentionPolicies_FaultedTicks", "\"FaultedTicks\" >= 0");
            t.HasCheckConstraint("CK_FoundationRetentionPolicies_FinishedTicks", "\"FinishedTicks\" >= 0");
            t.HasCheckConstraint("CK_FoundationRetentionPolicies_Revision", "\"Revision\" > 0");
        });
        b.HasKey(x => x.Tenant);
    }
}
