using System.Text.RegularExpressions;
using Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore.Entities;
using Elsa.Persistence.EntityFramework;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore;

public sealed class ActorFoundationMySqlDbContext(DbContextOptions<ActorFoundationMySqlDbContext> options) : ActorFoundationDbContext(options),
    IEfMigrationPrecondition
{
    public const string ExpectedProviderName = EfProviderNames.MySql;

    string? IEfMigrationPrecondition.GetScriptSql() => ActorFoundationScriptPrecondition.MySql(this);

    Task<string?> IEfMigrationPrecondition.GetRefusalAsync(CancellationToken cancellationToken) => ActorFoundationStorePrecondition.GetRefusalAsync(this, $"""
        SELECT EXISTS (SELECT * FROM information_schema.tables WHERE table_schema = DATABASE() AND table_name = '{ActorFoundationStorePrecondition.MarkerTable}') AS `Value`
        """, cancellationToken);

    protected override void ConfigureProvider(ModelBuilder modelBuilder)
    {
        NumberRows(modelBuilder, "MySQL:ValueGenerationStrategy", "bigint AUTO_INCREMENT");
        IndexOperatorCommands(modelBuilder);
        modelBuilder.Entity<MessageEntity>(b =>
        {
            // MySQL numbers a column only when the table is created with a key on it.
            b.HasAlternateKey(x => x.Seq);
            b.HasIndex(x => new { x.Partition, x.Seq }, "IX_elsa_engine_message_Partition_Seq");
        });
        modelBuilder.Entity<EventPublicationEntity>(b =>
        {
            // Only publications with a receipt are unique. A unique index leaves out the rows where a column is null.
            const string column = "ReceiptOperation", name = "IX_elsa_engine_event_publication_Replay";
            b.Property<string?>(column).HasMaxLength(KeyLength.Digest).HasComputedColumnSql("CASE WHEN `ReceiptUntil` IS NOT NULL THEN `Operation` END");
            b.Metadata.RemoveIndex(b.Metadata.FindIndex(name)!);
            b.HasIndex([nameof(EventPublicationEntity.Tenant), nameof(EventPublicationEntity.Key), column], name).IsUnique();
        });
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
            "`Jobs` IS NULL OR coalesce(json_length(`Jobs`, '$.Entries') > 0, false)"));
        ApplyOrdinalCollation(modelBuilder, ExpectedProviderName);
        MapDocuments(modelBuilder, "json");
    }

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
            // Without a filter, some of them only repeat the primary key.
            if (!columns.SequenceEqual(entity.FindPrimaryKey()!.Properties)) entity.AddIndex(columns, index.Name!).IsUnique = index.IsUnique;
        }
    }
}
