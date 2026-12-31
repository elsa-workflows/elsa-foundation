using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Configuration;











internal sealed class PreparedStartConfiguration : IEntityTypeConfiguration<PreparedStartEntity>
{
    public void Configure(EntityTypeBuilder<PreparedStartEntity> b)
    {
        b.ToTable("elsa_engine_prepared_start", t =>
        {
            t.HasCheckConstraint("CK_elsa_engine_prepared_start_Deadline", "\"Deadline\" > 0");
            t.HasCheckConstraint("CK_elsa_engine_prepared_start_Fingerprint", "length(\"Fingerprint\") = 67");
            t.HasCheckConstraint("CK_elsa_engine_prepared_start_FirstRevision", "\"FirstRevision\" > 0");
            t.HasCheckConstraint("CK_elsa_engine_prepared_start_Operation", "length(\"Operation\") = 64");
            t.HasCheckConstraint("CK_elsa_engine_prepared_start_Reference", "length(\"Reference\") = 64");
        });
        b.HasKey(x => x.Reference);
        b.HasIndex(x => new { x.Tenant, x.Deadline, x.Reference }, "IX_elsa_engine_prepared_start_Deadline");
    }
}

internal sealed class PreparedWaitReceiptConfiguration : IEntityTypeConfiguration<PreparedWaitReceiptEntity>
{
    public void Configure(EntityTypeBuilder<PreparedWaitReceiptEntity> b)
    {
        b.ToTable("elsa_engine_prepared_wait_receipt", t =>
        {
            t.HasCheckConstraint("CK_elsa_engine_prepared_wait_receipt_Cohort", "length(\"Cohort\") = 64");
            t.HasCheckConstraint("CK_elsa_engine_prepared_wait_receipt_Count", "\"Count\" BETWEEN 0 AND 10000");
            t.HasCheckConstraint("CK_elsa_engine_prepared_wait_receipt_Operation", "length(\"Operation\") = 64");
            t.HasCheckConstraint("CK_elsa_engine_prepared_wait_receipt_Request", "length(\"Request\") = 64");
        });
        b.HasKey(x => new { x.Tenant, x.Operation });
    }
}

internal sealed class RootResponseConfiguration : IEntityTypeConfiguration<RootResponseEntity>
{
    public void Configure(EntityTypeBuilder<RootResponseEntity> b)
    {
        b.ToTable("elsa_engine_root_response", t =>
        {
            t.HasCheckConstraint("CK_elsa_engine_root_response_Payload", "octet_length(\"Payload\") <= 16728064 AND (\"Present\" OR \"Payload\" IS NULL)");
            t.HasCheckConstraint("CK_elsa_engine_root_response_ResponseKey", "length(\"ResponseKey\") = 64");
        });
        b.HasKey(x => x.Reference);
    }
}
