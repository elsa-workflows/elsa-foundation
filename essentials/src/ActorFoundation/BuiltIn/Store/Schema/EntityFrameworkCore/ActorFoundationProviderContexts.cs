using Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore.Entities;
using Elsa.Persistence.EntityFramework;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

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
        // The numbered columns name their type, so that the migrations need no provider package.
        modelBuilder.Model.RemoveAnnotation("Npgsql:ValueGenerationStrategy");
        modelBuilder.Entity<MessageEntity>().Property(x => x.Seq).HasColumnType("bigserial");
        modelBuilder.Entity<EventStartTargetEntity>().Property(x => x.Ordinal).HasColumnType("bigserial");
        modelBuilder.Entity<EventPublicationEntity>().Property(x => x.Ordinal).HasColumnType("bigserial");

        modelBuilder.Entity<RootBirthEntity>().ToTable(t => t.HasCheckConstraint("CK_FoundationRootBirths_Tenant", Tenant));
        modelBuilder.Entity<RetentionPolicyEntity>().ToTable(t => t.HasCheckConstraint("CK_FoundationRetentionPolicies_Tenant", Tenant));
        modelBuilder.Entity<ChildCascadeEntity>().ToTable(t => t.HasCheckConstraint("CK_FoundationRootChildCascades_Children", """
            "Cursor" < jsonb_array_length("Children") + coalesce(jsonb_array_length("Jobs"->'Entries'), 0)
            """));
        modelBuilder.Entity<ChildCascadeEntity>().ToTable(t => t.HasCheckConstraint("CK_FoundationRootChildCascades_Jobs", """
            "Jobs" IS NULL OR coalesce(jsonb_array_length("Jobs"->'Entries') > 0, false)
            """));

        modelBuilder.Entity<JournalEntryEntity>(b =>
        {
            b.HasIndex(x => new { x.Partition, x.Instance }, "IX_Journal_Partition_Instance");
            b.HasIndex(x => new { x.Partition, x.Instance, x.Revision }, "IX_FoundationRootJournal_Outcome").HasFilter("\"Entries\" LIKE '{\"Outcome\":%'");
        });
        modelBuilder.Entity<MessageEntity>(b =>
        {
            b.HasIndex(x => new { x.Partition, x.Target, x.Seq }, "IX_Messages_Partition_Target_Seq").HasFilter("NOT \"Done\"");
            b.HasIndex(x => x.KeepUntil, "IX_Messages_KeepUntil").HasFilter("\"Done\" AND \"FoundationKeptBy\" IS NULL");
            b.HasIndex(x => new { x.Partition, x.Seen, x.Due, x.Seq }, "IX_FoundationRootInbox_CohortGroups")
                .HasFilter("\"EventMatch\" IS NULL AND NOT \"Done\" AND \"InboxScope\" = -4 AND \"Id\" LIKE 'operator/%'")
                .HasAnnotation("Npgsql:IndexInclude", new[] { nameof(MessageEntity.Target) });
            b.HasIndex(x => new { x.Partition, x.Target, x.Seq }, "IX_FoundationRootOperators_Pending")
                .HasFilter("\"InboxScope\" = -4 AND \"Id\" LIKE 'operator/%' AND NOT \"Done\"")
                .HasAnnotation("Npgsql:IndexInclude", new[] { nameof(MessageEntity.Due) });
            b.HasIndex(x => new { x.Partition, x.Target, x.FoundationKeptBy, x.Seq, x.Id }, "IX_FoundationRootInbox_RecoveryKept")
                .HasFilter("\"InboxScope\" IN (-4, -5) AND \"EventMatch\" IS NULL AND \"Done\" AND \"FoundationKeptBy\" IN (0, 1)");
        });
        ApplyOrdinalCollation(modelBuilder, ExpectedProviderName);

        // JSON the database reads into has a type of its own, without an order.
        PropertyBuilder<string>[] documents = [modelBuilder.Entity<ActorListItemEntity>().Property(x => x.Type),
            modelBuilder.Entity<ActorListItemEntity>().Property(x => x.Labels), modelBuilder.Entity<ChildCascadeEntity>().Property(x => x.Children),
            modelBuilder.Entity<ChildCascadeEntity>().Property(x => x.Jobs)];
        foreach (var document in documents) document.HasColumnType("jsonb").Metadata.SetCollation(null);
    }

    private const string Tenant = "length(\"Tenant\") BETWEEN 1 AND 64 AND \"Tenant\" !~ '[^a-z0-9-]'";
}

public sealed class ActorFoundationSqliteDbContext(DbContextOptions<ActorFoundationSqliteDbContext> options) : ActorFoundationDbContext(options),
    IEfMigrationPrecondition
{
    public const string ExpectedProviderName = EfProviderNames.Sqlite;

    Task<string?> IEfMigrationPrecondition.GetRefusalAsync(CancellationToken cancellationToken) => ActorFoundationStorePrecondition.GetRefusalAsync(
        this, "SELECT EXISTS (SELECT 1 FROM sqlite_schema WHERE type = 'table' AND name = 'KernelStoreVersions') AS \"Value\"", cancellationToken);

    protected override void ConfigureProvider(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<RootBirthEntity>().ToTable(t => t.HasCheckConstraint("CK_FoundationRootBirths_Tenant", Tenant));
        modelBuilder.Entity<RetentionPolicyEntity>().ToTable(t => t.HasCheckConstraint("CK_FoundationRetentionPolicies_Tenant", Tenant));
        modelBuilder.Entity<ChildCascadeEntity>().ToTable(t => t.HasCheckConstraint("CK_FoundationRootChildCascades_Children", """
            json_valid("Children") AND json_type("Children") = 'array' AND
            "Cursor" < json_array_length("Children") + coalesce(json_array_length("Jobs", '$.Entries'), 0)
            """));
        modelBuilder.Entity<ChildCascadeEntity>().ToTable(t => t.HasCheckConstraint("CK_FoundationRootChildCascades_Jobs", """
            "Jobs" IS NULL OR json_valid("Jobs") AND coalesce(json_array_length("Jobs", '$.Entries') > 0, false)
            """));

        // Removing an actor from the list removes its history with it. The PostgreSQL store deletes both.
        modelBuilder.Entity<WorkflowHistoryEntity>().HasOne<ActorListItemEntity>().WithMany()
            .HasForeignKey(x => new { x.Tenant, x.Reference }).OnDelete(DeleteBehavior.Cascade);

        // SQLite reads a journal by its position, and has no INCLUDE: covered columns join the key.
        modelBuilder.Entity<JournalEntryEntity>(b =>
        {
            b.HasIndex(x => new { x.Partition, x.Instance, x.Position }, "IX_Journal_Partition_Instance_Position");
            b.HasIndex(x => new { x.Instance, x.Partition, x.Revision }, "IX_FoundationRootJournal_Outcome").HasFilter("\"Entries\" GLOB '{\"Outcome\":*'");
        });
        modelBuilder.Entity<MessageEntity>(b =>
        {
            // One writer at a time: the store assigns the next number under the write lock.
            b.Property(x => x.Seq).ValueGeneratedNever();
            b.HasIndex(x => new { x.Partition, x.Seen, x.Due, x.Seq, x.Target }, "IX_FoundationRootInbox_CohortGroups")
                .HasFilter("\"EventMatch\" IS NULL AND NOT \"Done\" AND \"InboxScope\" = -4 AND \"Id\" GLOB 'operator/*'");
            b.HasIndex(x => new { x.Partition, x.Seq, x.Target, x.Due, x.Seen }, "IX_FoundationRootInbox_CohortSequence")
                .HasFilter("\"EventMatch\" IS NULL AND NOT \"Done\" AND \"InboxScope\" = -4 AND \"Id\" GLOB 'operator/*'");
            b.HasIndex(x => new { x.Partition, x.Target, x.Seq, x.Due }, "IX_FoundationRootOperators_Pending")
                .HasFilter("\"InboxScope\" = -4 AND \"Id\" GLOB 'operator/*' AND NOT \"Done\"");
            b.HasIndex(x => new { x.Partition, x.Target, x.Seq, x.Id, x.InboxScope }, "IX_FoundationRootInbox_Kept")
                .HasFilter("\"FoundationKeptBy\" IS NOT NULL");
        });
        ApplyOrdinalCollation(modelBuilder, ExpectedProviderName);
    }

    private const string Tenant = "length(\"Tenant\") BETWEEN 1 AND 64 AND instr(\"Tenant\", char(0)) = 0 AND \"Tenant\" NOT GLOB '*[^a-z0-9-]*'";
}
