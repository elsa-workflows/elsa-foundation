using Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore.Configuration;

internal sealed class WorkerAssignmentConfiguration : IEntityTypeConfiguration<WorkerAssignmentEntity>
{
    public void Configure(EntityTypeBuilder<WorkerAssignmentEntity> b)
    {
        b.ToTable("elsa_engine_worker_assignment", t =>
        {
            t.HasCheckConstraint("CK_elsa_engine_worker_assignment_Creation", "\"Creation\" > 0 AND \"OriginCreation\" > 0");
            t.HasCheckConstraint("CK_elsa_engine_worker_assignment_Generation", "\"Generation\" >= 0 AND \"AttemptNumber\" >= 0 AND \"FailedAttempts\" >= 0");
            t.HasCheckConstraint("CK_elsa_engine_worker_assignment_Deadline", "\"Deadline\" > 0");
            t.HasCheckConstraint("CK_elsa_engine_worker_assignment_Slot", "\"Slot\" > 0");
            t.HasCheckConstraint("CK_elsa_engine_worker_assignment_AvailableAt", """
                "AvailableAt" IS NULL OR ("Slot" IS NULL AND "ReceiptUntil" IS NULL)
                """);
            t.HasCheckConstraint("CK_elsa_engine_worker_assignment_Pending", """
                "PendingResult" IS NULL OR ("ReceiptUntil" IS NULL AND "Slot" IS NOT NULL AND "EnteredAt" IS NOT NULL)
                """);
            t.HasCheckConstraint("CK_elsa_engine_worker_assignment_Assignment", """
                ("ReceiptUntil" IS NULL AND "ReceiptResult" IS NULL AND
                  (("Slot" IS NULL AND "Worker" IS NULL AND "Attempt" IS NULL AND "LeaseUntil" IS NULL AND "EnteredAt" IS NULL) OR
                   ("Slot" IS NOT NULL AND "Worker" IS NOT NULL AND "Attempt" IS NOT NULL AND "LeaseUntil" IS NOT NULL AND "AttemptNumber" > 0))) OR
                ("ReceiptUntil" IS NOT NULL AND length("ReceiptResult") = 32 AND "ReceiptResult" IS NOT NULL AND "Slot" IS NULL AND
                  "Worker" IS NOT NULL AND "Attempt" IS NOT NULL AND "LeaseUntil" IS NULL AND "EnteredAt" IS NOT NULL AND "AttemptNumber" > 0)
                """);
        });
        b.HasKey(x => new { x.Tenant, x.Partition, x.Actor, x.Creation, x.Generation });
        b.Property(x => x.AttemptNumber).HasDefaultValue(0);
        b.Property(x => x.FailedAttempts).HasDefaultValue(0);
        b.Property(x => x.Pool).HasDefaultValue(WorkerAssignmentEntity.DefaultPool);
        b.HasIndex(x => new { x.Tenant, x.OriginPartition, x.OriginActor, x.OriginCreation, x.Slot }, "IX_elsa_engine_worker_assignment_OriginSlot")
            .IsUnique().HasFilter("\"Slot\" IS NOT NULL");
        b.HasIndex(x => new { x.Partition, x.Tenant, x.Actor, x.Creation, x.Generation }, "IX_elsa_engine_worker_assignment_PendingResult")
            .HasFilter("\"PendingResult\" IS NOT NULL");
        b.HasIndex(x => new { x.Tenant, x.ReceiptUntil }, "IX_elsa_engine_worker_assignment_ReceiptDue")
            .HasFilter("\"ReceiptUntil\" IS NOT NULL");
        b.HasIndex(x => new { x.Tenant, x.Pool, x.Partition, x.Actor, x.Creation, x.Generation }, "IX_elsa_engine_worker_assignment_Queued")
            .HasFilter("\"Slot\" IS NULL AND \"ReceiptUntil\" IS NULL");
    }
}
