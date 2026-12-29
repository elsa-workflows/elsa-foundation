using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore;
using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Configuration;
using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Xunit;

namespace Elsa.Workflows.Engine.Persistence.Schema.Tests;

/// <summary>Rules that a trigger used to enforce and that the EF model now holds.</summary>
public sealed class SchemaRuleTests
{
    [Fact]
    public void Actor_mappings_and_message_numbering_only_add_actor_rows()
    {
        Type[] expected =
        [
            typeof(PartitionEntity), typeof(NodeEntity), typeof(InstanceEntity), typeof(MessageEntity), typeof(SubscriptionEntity),
            typeof(JournalEntryEntity), typeof(ActorListItemEntity), typeof(ReferenceIssuerEntity), typeof(RootBirthEntity),
            typeof(StartReceiptEntity), typeof(ExclusiveStartEntity), typeof(DirectReceiptEntity), typeof(ChildCascadeEntity),
            typeof(WorkerAssignmentEntity), typeof(OperatorReceiptEntity), typeof(ParkSkippedEventEntity), typeof(RetentionPolicyEntity)
        ];
        var builder = new ModelBuilder();
        ActorMappings.Apply(builder);
        AssertActorRows();

        // Entity<MessageEntity>() would create a missing message type without its key and indexes.
        ActorMappings.NumberMessages(builder, "Npgsql:ValueGenerationStrategy", "bigserial");
        AssertActorRows();

        void AssertActorRows() => Assert.Equal(expected.OrderBy(type => type.Name, StringComparer.Ordinal),
            builder.Model.GetEntityTypes().Select(entity => entity.ClrType).OrderBy(type => type.Name, StringComparer.Ordinal));
    }

    [Fact]
    public async Task A_run_keeps_the_revision_it_was_admitted_at()
    {
        await using var context = new EngineSqliteDbContext(
            new DbContextOptionsBuilder<EngineSqliteDbContext>().UseSqlite("Data Source=:memory:").Options);
        var birth = context.Attach(new RootBirthEntity { Reference = "run", Tenant = "tenant", Actor = "0/run", Creator = "creator", Fingerprint = "f", FirstRevision = 1 }).Entity;

        birth.FirstRevision = 2;

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => context.SaveChangesAsync());
        Assert.Contains(nameof(RootBirthEntity.FirstRevision), error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Tables_and_indexes_follow_one_naming_scheme()
    {
        var names = Models().SelectMany(model => model.Tables).Where(table => !table.Name.StartsWith("__", StringComparison.Ordinal))
            .SelectMany(table => Names(table).Select(name => (table.Name, name)));

        Assert.All(names, entry =>
        {
            Assert.Matches("^elsa_engine_[a-z_]+$", entry.Item1);
            // PostgreSQL cuts longer names off without a word.
            Assert.InRange(entry.name.Length, 1, 63);
            Assert.Contains(entry.Item1, entry.name, StringComparison.Ordinal);
        });
    }

    // SQL Server has no regular expressions, and allows no OR, LIKE or function in the filter of an index.
    // It also has no bare boolean such as "Done": its provider has to write a comparison.
    [Fact]
    public void An_index_filter_compares_columns_with_constants()
    {
        var filters = Models().SelectMany(model => model.Tables).SelectMany(table => table.Indexes).Where(index => index.Filter is not null);

        Assert.All(filters, index => Assert.DoesNotMatch(@"\b(OR|LIKE|GLOB|BETWEEN)\b|\(\s*\(|\w\(|""\s*[<>=]+\s*""", index.Filter!));
    }

    // A foreign key makes every commit lock rows of a table that all runs share. The store deletes what belongs together itself.
    [Fact]
    public void No_table_has_a_foreign_key() =>
        Assert.Empty(Models().SelectMany(model => model.Tables).SelectMany(table => table.ForeignKeyConstraints).Select(key => key.Name));

    /// <summary>SQL Server allows 1,700 bytes in an index and stores two bytes per character. MySQL allows 3,072 and counts four.</summary>
    [Fact]
    public void Every_key_and_index_fits_SQL_Server_and_MySQL()
    {
        var keys = Models().SelectMany(model => model.Tables).SelectMany(table =>
            table.Indexes.Select(index => (index.Name, index.Columns))
                .Concat(table.UniqueConstraints.Select(key => (key.Name, key.Columns))));

        Assert.All(keys, key =>
        {
            var lengths = key.Columns.Select(column => (column.Name, Length: Length(column))).ToArray();
            Assert.All(lengths, column => Assert.True(column.Length is not null, $"{key.Name}: {column.Name} has no maximum length"));
            var characters = lengths.Sum(column => column.Length!.Value);
            Assert.True(characters <= 768, $"{key.Name} holds up to {characters} characters");
        });

        // A number takes at most eight bytes, which is two characters in MySQL and four in SQL Server.
        static int? Length(IColumn column) => column.PropertyMappings[0].Property is var property &&
            property.ClrType == typeof(string) || property.ClrType == typeof(byte[]) ? property.GetMaxLength() : 4;
    }

    /// <summary>Without one, SQL Server keeps the pages that deleted rows leave empty.</summary>
    [Fact]
    public void Every_table_of_SQL_Server_has_a_clustered_index()
    {
        const string clustered = "SqlServer:Clustered";
        using var context = SqlServer();

        Assert.All(Model(context).Tables, table => Assert.True(
            table.PrimaryKey!.MappedKeys.Single().FindAnnotation(clustered)?.Value is not false ||
            table.Indexes.Any(index => index.MappedIndexes.Single().FindAnnotation(clustered)?.Value is true), table.Name));
    }

    private static IEnumerable<string> Names(ITable table) =>
        table.Indexes.Select(index => index.Name).Concat(table.UniqueConstraints.Select(key => key.Name)).Concat(table.CheckConstraints.Select(check => check.Name!));

    private static IEnumerable<IRelationalModel> Models()
    {
        using var sqlite = new EngineSqliteDbContext(new DbContextOptionsBuilder<EngineSqliteDbContext>().UseSqlite("Data Source=:memory:").Options);
        using var postgres = new EnginePostgreSqlDbContext(
            new DbContextOptionsBuilder<EnginePostgreSqlDbContext>().UseNpgsql("Host=localhost;Database=elsa").Options);
        using var sqlServer = SqlServer();
        using var mySql = new EngineMySqlDbContext(new DbContextOptionsBuilder<EngineMySqlDbContext>().UseMySQL("Server=localhost").Options);
        DbContext[] contexts = [sqlite, postgres, sqlServer, mySql];
        return [.. contexts.Select(Model)];
    }

    private static EngineSqlServerDbContext SqlServer() =>
        new(new DbContextOptionsBuilder<EngineSqlServerDbContext>().UseSqlServer("Server=localhost").Options);

    private static IRelationalModel Model(DbContext context) => context.GetService<IDesignTimeModel>().Model.GetRelationalModel();
}
