using System.Data;
using System.Linq.Expressions;
using System.Text.RegularExpressions;
using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities;
using Elsa.Persistence.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Query.SqlExpressions;
using Microsoft.EntityFrameworkCore.Storage;

namespace Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore;

public sealed class EngineSqlServerDbContext(DbContextOptions<EngineSqlServerDbContext> options) : EngineDbContext(options),
    IEfMigrationPrecondition
{
    public const string ExpectedProviderName = EfProviderNames.SqlServer;

    /// <summary>
    /// Why the engine can't use this database, or no row. Without READ_COMMITTED_SNAPSHOT its readers and writers wait for each other, and
    /// without ALLOW_SNAPSHOT_ISOLATION it can't read several tables as of one moment. The database can hold other applications too, so
    /// only its owner changes the settings.
    /// </summary>
    internal const string SettingRefusalSql = """
        SELECT CONCAT('The workflow engine needs settings that are off in this database. Turn them on while nothing else uses the database:',
            IIF(is_read_committed_snapshot_on = 0, CONCAT(' ALTER DATABASE ', QUOTENAME(name), ' SET READ_COMMITTED_SNAPSHOT ON;'), ''),
            IIF(snapshot_isolation_state <> 1, CONCAT(' ALTER DATABASE ', QUOTENAME(name), ' SET ALLOW_SNAPSHOT_ISOLATION ON;'), '')) AS [Value]
        FROM sys.databases WHERE database_id = DB_ID() AND (is_read_committed_snapshot_on = 0 OR snapshot_isolation_state <> 1)
        """;

    string? IEfMigrationPrecondition.GetScriptSql() => EngineScriptPrecondition.SqlServer(this);

    async Task<string?> IEfMigrationPrecondition.GetRefusalAsync(CancellationToken cancellationToken)
    {
        if (await this.GetService<IRelationalDatabaseCreator>().ExistsAsync(cancellationToken))
            return await EngineStorePrecondition.GetRefusalAsync(this,
                $"SELECT CAST(IIF(OBJECT_ID(N'{EngineStorePrecondition.Table(this, EngineStorePrecondition.MarkerTable)}') IS NULL, 0, 1) AS bit) AS [Value]",
                cancellationToken, SettingRefusalSql);

        // EF would create it with only one of the settings, and the next start would refuse it.
        var database = this.GetService<ISqlGenerationHelper>().DelimitIdentifier(Database.GetDbConnection().Database);
        return "The workflow engine can't find this database, or its user can't open it. To create it: " +
            $"CREATE DATABASE {database}; ALTER DATABASE {database} SET READ_COMMITTED_SNAPSHOT ON; ALTER DATABASE {database} SET ALLOW_SNAPSHOT_ISOLATION ON;";
    }

    /// <summary>
    /// Refuses a user that would look for the engine's tables in another schema than the one they are in. A connection string can't name a
    /// schema here, as it can on PostgreSQL, so only the user's own default counts.
    /// </summary>
    internal async Task RequireDefaultSchemaAsync(string schema, CancellationToken cancellationToken)
    {
        // The migrator reports a database that is missing.
        if (!await Database.CanConnectAsync(cancellationToken)) return;
        var user = await Database.SqlQuery<string>($"SELECT USER_NAME() AS [Value] WHERE SCHEMA_NAME() <> {schema}").SingleOrDefaultAsync(cancellationToken);
        if (user is null) return;
        throw new InvalidOperationException($"The workflow engine uses the default schema of its database user, and Elsa's tables go into '{schema}'. " +
            (user == "dbo" ? $"The user dbo can't have another one, so connect as a user of its own with default schema '{schema}'."
                : $"Run this in the database: ALTER USER [{user.Replace("]", "]]")}] WITH DEFAULT_SCHEMA = [{schema}];"));
    }

    protected override void ConfigureProvider(ModelBuilder modelBuilder)
    {
        NumberRows(modelBuilder, "SqlServer:ValueGenerationStrategy", "bigint IDENTITY");
        AddNodeSignals(modelBuilder, "bigint IDENTITY");
        IndexOperatorCommands(modelBuilder, "SqlServer:Include");
        foreach (var entity in modelBuilder.Model.GetEntityTypes())
        {
            RewriteCheckConstraints(entity, sql => Translate(entity, sql));
            foreach (var index in entity.GetIndexes().Where(index => index.GetFilter() is not null)) index.SetFilter(Translate(entity, index.GetFilter()!));

            // A clustered index holds at most 900 bytes, and a character takes two.
            var key = entity.FindPrimaryKey()!;
            if (key.Properties.Sum(column => column.ClrType == typeof(string) ? column.GetMaxLength() * 2 : 8) > 900) key.SetAnnotation(Clustered, false);
        }

        // A table without a clustered index keeps the pages that its deleted rows leave empty, so another index orders these.
        Order<MessageEntity>(nameof(MessageEntity.Seq)).IsUnique();
        Order<SubscriptionEntity>(nameof(SubscriptionEntity.Actor));
        Order<ParkSkippedEventEntity>(nameof(ParkSkippedEventEntity.Reference));
        Order<EventLiveReceiptEntity>(nameof(EventLiveReceiptEntity.Occurrence));
        Order<PagedEventStartEntity>(nameof(PagedEventStartEntity.Occurrence));
        modelBuilder.Entity<MessageEntity>().HasIndex(x => new { x.Partition, x.Seq }, "IX_elsa_engine_message_Partition_Seq");

        CheckTenants(modelBuilder, "DATALENGTH([Tenant]) BETWEEN 2 AND 128 AND [Tenant] NOT LIKE '%[^a-z0-9-]%'");
        // A constraint can't count the entries of a JSON array here, so the store alone keeps the cursor within them.
        modelBuilder.Entity<ChildCascadeEntity>().ToTable(t => t.HasCheckConstraint("CK_elsa_engine_child_cascade_Children",
            "ISJSON([Children]) = 1 AND [Children] LIKE '[[]%'"));
        modelBuilder.Entity<ChildCascadeEntity>().ToTable(t => t.HasCheckConstraint("CK_elsa_engine_child_cascade_Jobs",
            "[Jobs] IS NULL OR ISJSON([Jobs]) = 1 AND JSON_QUERY([Jobs], '$.Entries[0]') IS NOT NULL"));
        ApplyOrdinalCollation(modelBuilder, ExpectedProviderName);
        modelBuilder.HasDbFunction(() => ByteCount("")).HasTranslation(text => CountBytes(text[0]));

        IndexBuilder Order<TRow>(params string[] columns) where TRow : class
        {
            var table = modelBuilder.Entity<TRow>();
            return table.HasIndex(columns, $"IX_{table.Metadata.GetTableName()}_{string.Join('_', columns)}").HasAnnotation(Clustered, true);
        }
    }

    // Text is stored as UTF-16, so it is converted to UTF-8 first.
    private static SqlExpression CountBytes(SqlExpression text)
    {
        var utf8 = new SqlUnaryExpression(ExpressionType.Convert, new CollateExpression(text, Utf8Collation), typeof(string),
            new StringTypeMapping("varchar(max)", DbType.AnsiString));
        var count = new SqlFunctionExpression("DATALENGTH", [utf8], nullable: true, [true], typeof(long), new LongTypeMapping("bigint"));
        return new SqlUnaryExpression(ExpressionType.Convert, count, typeof(int), new IntTypeMapping("int"));
    }

    // The binary UTF-8 collation doesn't convert a text that has a binary collation already.
    private const string Utf8Collation = "Latin1_General_100_CI_AS_SC_UTF8";

    private const string Clustered = "SqlServer:Clustered";

    /// <summary>
    /// The model writes its constraints and filters for PostgreSQL and SQLite. SQL Server has no boolean expressions as values, its
    /// <c>LEN</c> ignores spaces at the end, and it stores text as UTF-16.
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
                    ? $"DATALENGTH(CONVERT(varchar(max), {name} COLLATE {Utf8Collation}))" : $"DATALENGTH({name})", StringComparison.Ordinal)
                .Replace($"length({name})", $"DATALENGTH({name}){(text ? " / 2" : "")}", StringComparison.Ordinal);
        }

        sql = Regex.Replace(sql, @"\((""\w+"" IS NULL)\)", "IIF($1, 1, 0)");
        sql = Regex.Replace(sql, @"\btrue\b", "1");
        sql = Regex.Replace(sql, @"\bfalse\b", "0");
        return Regex.Replace(sql, @"""(\w+)""", "[$1]");
    }
}
