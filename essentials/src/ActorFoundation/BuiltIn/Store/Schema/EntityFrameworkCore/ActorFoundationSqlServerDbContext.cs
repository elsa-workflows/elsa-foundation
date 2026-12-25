using System.Text.RegularExpressions;
using Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore.Entities;
using Elsa.Persistence.EntityFramework;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Storage;

namespace Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore;

public sealed class ActorFoundationSqlServerDbContext(DbContextOptions<ActorFoundationSqlServerDbContext> options) : ActorFoundationDbContext(options),
    IEfMigrationPrecondition
{
    public const string ExpectedProviderName = EfProviderNames.SqlServer;

    /// <summary>
    /// Why the engine can't use this database, or no row. Without this setting its readers and writers wait for each other. The database
    /// can hold other applications too, so only its owner changes the setting.
    /// </summary>
    internal const string SettingRefusalSql = """
        SELECT CONCAT('The workflow engine needs READ_COMMITTED_SNAPSHOT, which is off in this database. Turn it on while nothing else uses the database: ',
            'ALTER DATABASE ', QUOTENAME(DB_NAME()), ' SET READ_COMMITTED_SNAPSHOT ON;') AS [Value]
        FROM sys.databases WHERE database_id = DB_ID() AND is_read_committed_snapshot_on = 0
        """;

    string? IEfMigrationPrecondition.GetScriptSql() => ActorFoundationScriptPrecondition.SqlServer(this);

    async Task<string?> IEfMigrationPrecondition.GetRefusalAsync(CancellationToken cancellationToken)
    {
        // EF turns the setting on when it creates the database.
        if (!await this.GetService<IRelationalDatabaseCreator>().ExistsAsync(cancellationToken)) return null;
        return await Database.SqlQueryRaw<string>(SettingRefusalSql).SingleOrDefaultAsync(cancellationToken)
            ?? await ActorFoundationStorePrecondition.GetRefusalAsync(this,
                $"SELECT CAST(IIF(OBJECT_ID(N'{ActorFoundationStorePrecondition.Table(this, ActorFoundationStorePrecondition.MarkerTable)}') IS NULL, 0, 1) AS bit) AS [Value]",
                cancellationToken);
    }

    protected override void ConfigureProvider(ModelBuilder modelBuilder)
    {
        NumberRows(modelBuilder, "SqlServer:ValueGenerationStrategy", "bigint IDENTITY");
        IndexOperatorCommands(modelBuilder, "SqlServer:Include");
        foreach (var entity in modelBuilder.Model.GetEntityTypes())
        {
            RewriteCheckConstraints(entity, sql => Translate(entity, sql));
            foreach (var index in entity.GetIndexes().Where(index => index.GetFilter() is not null)) index.SetFilter(Translate(entity, index.GetFilter()!));

            // A clustered index holds at most 900 bytes, and a character takes two.
            var key = entity.FindPrimaryKey()!;
            if (key.Properties.Sum(column => column.ClrType == typeof(string) ? column.GetMaxLength() * 2 : 8) > 900) key.SetAnnotation(Clustered, false);
        }

        // Rows come and go all the time in these two, so another index orders them: a table without an order keeps its empty pages.
        modelBuilder.Entity<MessageEntity>(b =>
        {
            b.HasIndex(x => x.Seq, "IX_elsa_engine_message_Seq").IsUnique().HasAnnotation(Clustered, true);
            b.HasIndex(x => new { x.Partition, x.Seq }, "IX_elsa_engine_message_Partition_Seq");
        });
        modelBuilder.Entity<SubscriptionEntity>().HasIndex(x => x.Actor, "IX_elsa_engine_subscription_Actor").HasAnnotation(Clustered, true);

        CheckTenants(modelBuilder, "DATALENGTH([Tenant]) BETWEEN 2 AND 128 AND [Tenant] NOT LIKE '%[^a-z0-9-]%'");
        // A constraint can't count the entries of a JSON array here, so the store alone keeps the cursor within them.
        modelBuilder.Entity<ChildCascadeEntity>().ToTable(t => t.HasCheckConstraint("CK_elsa_engine_child_cascade_Children",
            "ISJSON([Children]) = 1 AND [Children] LIKE '[[]%'"));
        modelBuilder.Entity<ChildCascadeEntity>().ToTable(t => t.HasCheckConstraint("CK_elsa_engine_child_cascade_Jobs",
            "[Jobs] IS NULL OR ISJSON([Jobs]) = 1 AND JSON_QUERY([Jobs], '$.Entries[0]') IS NOT NULL"));
        ApplyOrdinalCollation(modelBuilder, ExpectedProviderName);
    }

    private const string Clustered = "SqlServer:Clustered";

    /// <summary>
    /// The model writes its constraints and filters for PostgreSQL and SQLite. SQL Server has no boolean expressions as values, its
    /// <c>LEN</c> ignores spaces at the end, and it stores text as UTF-16. The binary UTF-8 collation doesn't convert a text that has a
    /// binary collation already, so the measuring uses another one.
    /// </summary>
    private static string Translate(IMutableEntityType entity, string sql)
    {
        foreach (var column in entity.GetProperties())
        {
            var name = $"\"{column.Name}\"";
            var text = column.ClrType == typeof(string);
            if (column.ClrType == typeof(bool))
                sql = Regex.Replace(sql.Replace($"NOT {name}", $"{name} = 0", StringComparison.Ordinal), $"{name}(?! (=|IN|IS) )", $"{name} = 1");
            sql = sql
                .Replace($"octet_length({name})", text
                    ? $"DATALENGTH(CONVERT(varchar(max), {name} COLLATE Latin1_General_100_CI_AS_SC_UTF8))" : $"DATALENGTH({name})", StringComparison.Ordinal)
                .Replace($"length({name})", $"DATALENGTH({name}){(text ? " / 2" : "")}", StringComparison.Ordinal);
        }

        sql = Regex.Replace(sql, @"\((""\w+"" IS NULL)\)", "IIF($1, 1, 0)");
        sql = Regex.Replace(sql, @"\btrue\b", "1");
        sql = Regex.Replace(sql, @"\bfalse\b", "0");
        return Regex.Replace(sql, @"""(\w+)""", "[$1]");
    }
}
