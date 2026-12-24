using System.Reflection;
using Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore;
using Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore.Entities;
using Elsa.Persistence.EntityFramework;
using Elsa.Persistence.EntityFramework.Tooling;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Internal;

namespace Elsa.ActorFoundation.Store.Schema.Tests;

/// <summary>A second engine migration, which this build does not have yet: it moves the version marker to another protocol.</summary>
[Migration(Id)]
internal sealed class LaterMigration : Migration
{
    public const int MessageProtocol = 43;
    private const string Id = "20990101000000_Later";

    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.UpdateData(
        "KernelStoreVersions", "Id", 1, nameof(StoreVersionEntity.MessageProtocol), MessageProtocol);

    protected override void BuildTargetModel(ModelBuilder modelBuilder) => modelBuilder.Entity(typeof(StoreVersionEntity).FullName!, b =>
    {
        b.Property<int>(nameof(StoreVersionEntity.Id)).HasColumnType("integer");
        b.Property<int>(nameof(StoreVersionEntity.StoreSchema)).HasColumnType("integer");
        b.Property<int>(nameof(StoreVersionEntity.MessageProtocol)).HasColumnType("integer");
        b.Property<int>(nameof(StoreVersionEntity.JournalCodec)).HasColumnType("integer");
        b.HasKey(nameof(StoreVersionEntity.Id));
        b.ToTable("KernelStoreVersions");
        b.HasData(new { Id = 1, StoreSchema = 3, MessageProtocol, JournalCodec = 1 });
    });

    /// <summary>The engine's script with this migration added, made the way the persistence tool makes it.</summary>
    public static string Script()
    {
        var builder = new DbContextOptionsBuilder<ActorFoundationPostgreSqlDbContext>();
        EfRelationalProviderBinding.UseMigrationsFrom(builder, "PostgreSql", "Host=localhost;Database=elsa",
            ActorFoundationEfModule.HistoryTableName, typeof(ActorFoundationEfModule).Assembly);
        builder.ReplaceService<IMigrationsAssembly, WithLaterMigration>();
        using var context = new ActorFoundationPostgreSqlDbContext(builder.Options);
        return EfPostgreSqlScript.Rewrite(
            ActorFoundationEfModule.ModuleName,
            context.GetService<IMigrator>().GenerateScript(null, null, MigrationsSqlGenerationOptions.Script | MigrationsSqlGenerationOptions.Idempotent),
            context.GetService<IHistoryRepository>().GetCreateIfNotExistsScript(),
            ((IEfMigrationScriptPrecondition)context).GetMigrationScriptPrecondition());
    }

#pragma warning disable EF1001 // Elsa's own migrations assembly extends the same EF type.
    private sealed class WithLaterMigration(
        ICurrentDbContext currentContext,
        IDbContextOptions options,
        IMigrationsIdGenerator idGenerator,
        IDiagnosticsLogger<DbLoggerCategory.Migrations> logger)
        : MigrationsAssembly(currentContext, options, idGenerator, logger)
    {
        public override IReadOnlyDictionary<string, TypeInfo> Migrations =>
            new SortedDictionary<string, TypeInfo>(base.Migrations.ToDictionary(), StringComparer.Ordinal) { [Id] = typeof(LaterMigration).GetTypeInfo() };
    }
#pragma warning restore EF1001
}
