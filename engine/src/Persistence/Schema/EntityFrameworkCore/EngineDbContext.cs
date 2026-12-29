using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities;
using Elsa.Persistence.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore;

/// <summary>
/// The model of every table the workflow engine stores its state in. One context, so one migration set and
/// one history table covers them all.
/// </summary>
/// <remarks>
/// The migrations create the tables of the store that Elsa ships (ADR 0102). The engine's background jobs use this context. The rest of
/// the engine still has its own, <c>EngineDb</c>. The store without runs, which only tests use, creates its tables itself.
/// </remarks>
public abstract class EngineDbContext(DbContextOptions options) : DbContext(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasElsaDefaultSchema(this);
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(EngineDbContext).Assembly);
        modelBuilder.MapSchemaFinalization(EngineEfModule.HistoryModuleName);
        modelBuilder.HasDbFunction(() => ByteCount("")).HasName("octet_length").IsBuiltIn();
        ConfigureProvider(modelBuilder);
        modelBuilder.IndexSchemaVersionStamps();
    }

    /// <summary>In a query, how many bytes <paramref name="text"/> takes in UTF-8.</summary>
    internal static int ByteCount(string text) => throw new NotSupportedException("Only a query can count the bytes of a stored text.");

    /// <summary>Adds the parts of the model that a database writes in its own way.</summary>
    protected abstract void ConfigureProvider(ModelBuilder modelBuilder);

    /// <summary>
    /// Lets the database number the messages, publications and event starts. The type of the column says so, because the provider's own
    /// way would need its package in the migrations.
    /// </summary>
    protected static void NumberRows(ModelBuilder modelBuilder, string strategyAnnotation, string columnType)
    {
        modelBuilder.Model.RemoveAnnotation(strategyAnnotation);
        PropertyBuilder[] numbers = [modelBuilder.Entity<MessageEntity>().Property(x => x.Seq),
            modelBuilder.Entity<EventPublicationEntity>().Property(x => x.Ordinal), modelBuilder.Entity<EventStartTargetEntity>().Property(x => x.Ordinal)];
        foreach (var number in numbers) number.HasColumnType(columnType).Metadata.RemoveAnnotation(strategyAnnotation);
    }

    /// <summary>Adds the table through which nodes reach each other, on a database that can't notify its clients.</summary>
    protected static void AddNodeSignals(ModelBuilder modelBuilder, string numberType) => modelBuilder.Entity<NodeSignalEntity>(b =>
    {
        b.ToTable("elsa_engine_node_signal");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).HasColumnType(numberType);
        b.HasIndex(x => new { x.Node, x.Id }, "IX_elsa_engine_node_signal_Node");
    });

    protected static void RewriteCheckConstraints(IMutableEntityType entity, Func<string, string> rewrite)
    {
        foreach (var constraint in entity.GetCheckConstraints().ToArray())
        {
            entity.RemoveCheckConstraint(constraint.ModelName);
            entity.AddCheckConstraint(constraint.ModelName, rewrite(constraint.Sql));
        }
    }

    /// <summary>A tenant's name takes part in ids and addresses. <paramref name="sql"/> admits 1 to 64 of a-z, 0-9 and the hyphen.</summary>
    protected static void CheckTenants(ModelBuilder modelBuilder, string sql)
    {
        modelBuilder.Entity<RootBirthEntity>().ToTable(t => t.HasCheckConstraint("CK_elsa_engine_root_Tenant", sql));
        modelBuilder.Entity<RetentionPolicyEntity>().ToTable(t => t.HasCheckConstraint("CK_elsa_engine_retention_policy_Tenant", sql));
    }

    /// <summary>Gives the JSON that the database reads into a type of its own, which has no order.</summary>
    protected static void MapDocuments(ModelBuilder modelBuilder, string columnType)
    {
        PropertyBuilder[] documents = [modelBuilder.Entity<ActorListItemEntity>().Property(x => x.Type),
            modelBuilder.Entity<ActorListItemEntity>().Property(x => x.Labels), modelBuilder.Entity<ChildCascadeEntity>().Property(x => x.Children),
            modelBuilder.Entity<ChildCascadeEntity>().Property(x => x.Jobs)];
        foreach (var document in documents)
        {
            document.HasColumnType(columnType).Metadata.SetCollation(null);
            // EfOrdinalCollation tells MySQL's provider the collation a second time.
            document.Metadata.RemoveAnnotation("MySQL:Collation");
        }
    }

    /// <summary>The index that finds the operator commands of a workflow.</summary>
    /// <param name="includeAnnotation">What this database's provider calls the columns that an index only carries along, or null when
    /// the database has none. They then join the key.</param>
    protected static void IndexOperatorCommands(ModelBuilder modelBuilder, string? includeAnnotation = null) => modelBuilder.Entity<MessageEntity>(b =>
    {
        const string name = "IX_elsa_engine_message_Pending";
        string[] key = [nameof(MessageEntity.Partition), nameof(MessageEntity.Target), nameof(MessageEntity.Seq)];
        var index = includeAnnotation is null
            ? b.HasIndex([.. key, nameof(MessageEntity.Due)], name)
            : b.HasIndex(key, name).HasAnnotation(includeAnnotation, new[] { nameof(MessageEntity.Due) });
        index.HasFilter("\"InboxScope\" = -4 AND \"Id\" >= 'operator/' AND \"Id\" < 'operator0' AND NOT \"Done\"");
    });

    /// <summary>Compares and orders text by its bytes, whatever the language of the database.</summary>
    protected static void ApplyOrdinalCollation(ModelBuilder modelBuilder, string providerName) =>
        EfOrdinalCollation.Apply(modelBuilder, providerName, modelBuilder.Model.GetEntityTypes().SelectMany(entity => entity.GetProperties())
            .Where(property => property.ClrType == typeof(string)).Select(property => property.Name).Distinct().ToArray());
}
