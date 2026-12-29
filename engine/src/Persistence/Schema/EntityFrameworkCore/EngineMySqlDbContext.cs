using System.Text.RegularExpressions;
using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities;
using Elsa.Persistence.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore;

public sealed class EngineMySqlDbContext(DbContextOptions<EngineMySqlDbContext> options) : EngineDbContext(options),
    IEfMigrationPrecondition
{
    public const string ExpectedProviderName = EfProviderNames.MySql;

    string? IEfMigrationPrecondition.GetScriptSql() => EngineScriptPrecondition.MySql(this);

    async Task<string?> IEfMigrationPrecondition.GetRefusalAsync(CancellationToken cancellationToken)
    {
        if (await GetRefusalAsync(cancellationToken) is null) return null;

        // MySQL commits a migration step by step, so another host may be halfway through one. It holds this lock until it is done.
        await Database.OpenConnectionAsync(cancellationToken);
        try
        {
            await using var migrations = await this.GetService<IHistoryRepository>().AcquireDatabaseLockAsync(cancellationToken);
            return await GetRefusalAsync(cancellationToken);
        }
        finally
        {
            await Database.CloseConnectionAsync();
        }
    }

    private Task<string?> GetRefusalAsync(CancellationToken cancellationToken) => EngineStorePrecondition.GetRefusalAsync(this, $"""
        SELECT EXISTS (SELECT * FROM information_schema.tables WHERE table_schema = DATABASE() AND table_name = '{EngineStorePrecondition.MarkerTable}') AS `Value`
        """, cancellationToken);

    /// <summary>Whether a JSON document contains another one.</summary>
    internal static bool JsonContains(string document, string part) => throw new NotSupportedException("Only a query can call this.");

    protected override void ConfigureProvider(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDbFunction(() => JsonContains("", "")).HasName("json_contains").IsBuiltIn();
        NumberRows(modelBuilder, "MySQL:ValueGenerationStrategy", "bigint AUTO_INCREMENT");
        AddNodeSignals(modelBuilder, "bigint AUTO_INCREMENT");
        modelBuilder.Entity<NameLockEntity>(b =>
        {
            b.ToTable("elsa_engine_name_lock");
            b.HasKey(x => x.Id);
            b.Property(x => x.Id).ValueGeneratedNever();
        });
        IndexOperatorCommands(modelBuilder);
        modelBuilder.Entity<MessageEntity>(b =>
        {
            // MySQL numbers a column only when the table is created with a key on it.
            b.HasAlternateKey(x => x.Seq);
            b.HasIndex(x => new { x.Partition, x.Seq }, "IX_elsa_engine_message_Partition_Seq");
        });

        // The filter of this index asks for a range of ids. Only a column of its own keeps the other messages of a workflow out of the search.
        modelBuilder.Entity<MessageEntity>().Property<bool>(IsCommand)
            .HasComputedColumnSql("`InboxScope` = -4 AND `Id` >= 'operator/' AND `Id` < 'operator0'");
        ReplaceIndex<MessageEntity>("Pending", IsCommand, nameof(MessageEntity.Done), nameof(MessageEntity.Partition), nameof(MessageEntity.Target),
            nameof(MessageEntity.Seq), nameof(MessageEntity.Due));

        // The filters of these four ask for a value in a column that the index doesn't hold. Only publications with a receipt are unique:
        // a unique index leaves out the rows where a column is null.
        modelBuilder.Entity<EventPublicationEntity>().Property<bool?>(HasReceipt).HasComputedColumnSql("CASE WHEN `ReceiptUntil` IS NOT NULL THEN 1 END");
        ReplaceIndex<EventPublicationEntity>("Replay", nameof(EventPublicationEntity.Tenant), nameof(EventPublicationEntity.Key),
            nameof(EventPublicationEntity.Operation), HasReceipt).IsUnique();
        modelBuilder.Entity<WorkerAssignmentEntity>().Property<bool>(HasPendingResult).HasComputedColumnSql("`PendingResult` IS NOT NULL");
        ReplaceIndex<WorkerAssignmentEntity>("PendingResult", HasPendingResult, nameof(WorkerAssignmentEntity.Partition), nameof(WorkerAssignmentEntity.Tenant),
            nameof(WorkerAssignmentEntity.Actor), nameof(WorkerAssignmentEntity.Creation), nameof(WorkerAssignmentEntity.Generation));
        ReplaceIndex<SubscriptionEntity>("CatchUp", nameof(SubscriptionEntity.CatchThrough));

        foreach (var entity in modelBuilder.Model.GetEntityTypes())
        {
            RewriteCheckConstraints(entity, sql => Translate(entity, sql));
            ReplaceFilters(entity);
            // MySQL refuses a default for a text without a maximum length. The store always writes these columns.
            foreach (var column in entity.GetProperties().Where(column => column.ClrType == typeof(string) && column.GetMaxLength() is null))
                column.RemoveAnnotation(RelationalAnnotationNames.DefaultValue);
        }

        // MySQL refuses a constraint on a column it numbers.
        modelBuilder.Entity<EventStartTargetEntity>().Metadata.RemoveCheckConstraint("CK_elsa_engine_event_start_target_Ordinal");

        CheckTenants(modelBuilder, "char_length(`Tenant`) BETWEEN 1 AND 64 AND NOT regexp_like(`Tenant`, '[^a-z0-9-]', 'c')");
        modelBuilder.Entity<ChildCascadeEntity>().ToTable(t => t.HasCheckConstraint("CK_elsa_engine_child_cascade_Children",
            "json_type(`Children`) = 'ARRAY' AND `Cursor` < json_length(`Children`) + coalesce(json_length(`Jobs`, '$.Entries'), 0)"));
        modelBuilder.Entity<ChildCascadeEntity>().ToTable(t => t.HasCheckConstraint("CK_elsa_engine_child_cascade_Jobs",
            "`Jobs` IS NULL OR coalesce(json_type(json_extract(`Jobs`, '$.Entries')) = 'ARRAY' AND json_length(`Jobs`, '$.Entries') > 0, false)"));
        ApplyOrdinalCollation(modelBuilder, ExpectedProviderName);
        MapDocuments(modelBuilder, "json");

        IndexBuilder ReplaceIndex<TRow>(string name, params string[] columns) where TRow : class
        {
            var table = modelBuilder.Entity<TRow>();
            name = $"IX_{table.Metadata.GetTableName()}_{name}";
            table.Metadata.RemoveIndex(table.Metadata.FindIndex(name)!);
            return table.HasIndex(columns, name);
        }
    }

    private const string IsCommand = "IsCommand", HasReceipt = "HasReceipt", HasPendingResult = "HasPendingResult";

    /// <summary>The model writes its constraints for PostgreSQL and SQLite. MySQL quotes names in its own way, and its <c>length</c> counts bytes.</summary>
    private static string Translate(IMutableEntityType entity, string sql)
    {
        foreach (var column in entity.GetProperties().Where(column => column.ClrType == typeof(string)))
            sql = Regex.Replace(sql, $@"\blength\(""{column.Name}""\)", $"char_length(\"{column.Name}\")");
        return sql.Replace('"', '`');
    }

    /// <summary>
    /// MySQL has no filtered indexes. A column that the filter compares with one value leads the index instead, so that a query with the
    /// same condition still reads only the rows it needs.
    /// </summary>
    private static void ReplaceFilters(IMutableEntityType entity)
    {
        foreach (var index in entity.GetIndexes().Where(index => index.GetFilter() is not null).ToArray())
        {
            var fixedColumns = index.GetFilter()!.Split(" AND ")
                .Select(condition => Regex.Match(condition, @"^(?:NOT )?""(\w+)""(?: = -?\d+| IS NULL)?$")).Where(match => match.Success)
                .Select(match => entity.FindProperty(match.Groups[1].Value)!)
                .Where(column => column.ClrType.IsValueType || column.GetMaxLength() is not null);
            IMutableProperty[] columns = [.. fixedColumns.Union(index.Properties)];
            entity.RemoveIndex(index);
            entity.AddIndex(columns, index.Name!).IsUnique = index.IsUnique;
        }
    }
}
