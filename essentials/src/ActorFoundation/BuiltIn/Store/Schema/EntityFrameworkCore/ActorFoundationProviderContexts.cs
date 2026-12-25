using Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore.Entities;
using Elsa.Persistence.EntityFramework;
using Microsoft.EntityFrameworkCore;

namespace Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore;

public sealed class ActorFoundationPostgreSqlDbContext(DbContextOptions<ActorFoundationPostgreSqlDbContext> options) : ActorFoundationDbContext(options),
    IEfMigrationPrecondition
{
    public const string ExpectedProviderName = EfProviderNames.PostgreSql;

    string? IEfMigrationPrecondition.GetScriptSql() => ActorFoundationScriptPrecondition.PostgreSql(this);

    Task<string?> IEfMigrationPrecondition.GetRefusalAsync(CancellationToken cancellationToken) => ActorFoundationStorePrecondition.GetRefusalAsync(
        this, $"SELECT to_regclass('{ActorFoundationStorePrecondition.Table(this, ActorFoundationStorePrecondition.MarkerTable)}') IS NOT NULL AS \"Value\"",
        cancellationToken);

    protected override void ConfigureProvider(ModelBuilder modelBuilder)
    {
        NumberRows(modelBuilder, "Npgsql:ValueGenerationStrategy", "bigserial");

        CheckTenants(modelBuilder, "length(\"Tenant\") BETWEEN 1 AND 64 AND \"Tenant\" !~ '[^a-z0-9-]'");
        modelBuilder.Entity<ChildCascadeEntity>().ToTable(t => t.HasCheckConstraint("CK_elsa_engine_child_cascade_Children", """
            "Cursor" < jsonb_array_length("Children") + coalesce(jsonb_array_length("Jobs"->'Entries'), 0)
            """));
        modelBuilder.Entity<ChildCascadeEntity>().ToTable(t => t.HasCheckConstraint("CK_elsa_engine_child_cascade_Jobs", """
            "Jobs" IS NULL OR coalesce(jsonb_array_length("Jobs"->'Entries') > 0, false)
            """));

        modelBuilder.Entity<MessageEntity>().HasIndex(x => new { x.Partition, x.Seq }, "IX_elsa_engine_message_Partition_Seq");
        IndexOperatorCommands(modelBuilder, "Npgsql:IndexInclude");
        ApplyOrdinalCollation(modelBuilder, ExpectedProviderName);
        MapDocuments(modelBuilder, "jsonb");
    }
}

public sealed class ActorFoundationSqliteDbContext(DbContextOptions<ActorFoundationSqliteDbContext> options) : ActorFoundationDbContext(options),
    IEfMigrationPrecondition
{
    public const string ExpectedProviderName = EfProviderNames.Sqlite;

    Task<string?> IEfMigrationPrecondition.GetRefusalAsync(CancellationToken cancellationToken) => ActorFoundationStorePrecondition.GetRefusalAsync(
        this, "SELECT EXISTS (SELECT 1 FROM sqlite_schema WHERE type = 'table' AND name = 'elsa_engine_store_version') AS \"Value\"", cancellationToken);

    protected override void ConfigureProvider(ModelBuilder modelBuilder)
    {
        CheckTenants(modelBuilder, "length(\"Tenant\") BETWEEN 1 AND 64 AND instr(\"Tenant\", char(0)) = 0 AND \"Tenant\" NOT GLOB '*[^a-z0-9-]*'");
        modelBuilder.Entity<ChildCascadeEntity>().ToTable(t => t.HasCheckConstraint("CK_elsa_engine_child_cascade_Children", """
            json_valid("Children") AND json_type("Children") = 'array' AND
            "Cursor" < json_array_length("Children") + coalesce(json_array_length("Jobs", '$.Entries'), 0)
            """));
        modelBuilder.Entity<ChildCascadeEntity>().ToTable(t => t.HasCheckConstraint("CK_elsa_engine_child_cascade_Jobs", """
            "Jobs" IS NULL OR json_valid("Jobs") AND coalesce(json_array_length("Jobs", '$.Entries') > 0, false)
            """));

        modelBuilder.Entity<MessageEntity>(b =>
        {
            // One writer at a time: the store assigns the next number under the write lock.
            b.Property(x => x.Seq).ValueGeneratedNever();
            b.HasIndex(x => x.Seq, "IX_elsa_engine_message_Seq").IsUnique();
            b.HasIndex(x => new { x.Partition, x.Seq, x.Target, x.Due, x.Seen }, "IX_elsa_engine_message_CohortSequence")
                .HasFilter("\"EventMatch\" IS NULL AND NOT \"Done\" AND \"InboxScope\" = -4 AND \"Id\" >= 'operator/' AND \"Id\" < 'operator0'");
        });
        IndexOperatorCommands(modelBuilder);
        ApplyOrdinalCollation(modelBuilder, ExpectedProviderName);
    }
}
