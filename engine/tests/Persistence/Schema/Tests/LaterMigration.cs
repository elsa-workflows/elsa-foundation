using System.Reflection;
using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore;
using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities;
using Elsa.Persistence.EntityFramework;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Internal;

[assembly: EfModule(
    Elsa.Workflows.Engine.Persistence.Schema.Tests.LaterDbContext.ModuleName,
    typeof(ActorFoundationDbContext),
    HistoryModule = ActorFoundationEfModule.HistoryModuleName,
    SqlServer = typeof(Elsa.Workflows.Engine.Persistence.Schema.Tests.LaterDbContext),
    PostgreSql = typeof(Elsa.Workflows.Engine.Persistence.Schema.Tests.LaterDbContext),
    MySql = typeof(Elsa.Workflows.Engine.Persistence.Schema.Tests.LaterDbContext),
    ConnectsItself = true)]

namespace Elsa.Workflows.Engine.Persistence.Schema.Tests;

/// <summary>A second engine migration, which this build does not have yet: it moves the version marker to another protocol.</summary>
[Migration(Id)]
internal sealed class LaterMigration : Migration
{
    public const int MessageProtocol = ActorFoundationEfModule.MessageProtocol + 1;
    private const string Id = "20990101000000_Later";

    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.UpdateData(
        "elsa_engine_store_version", "Id", 1, nameof(StoreVersionEntity.MessageProtocol), MessageProtocol);

    protected override void BuildTargetModel(ModelBuilder modelBuilder) => BuildVersionModel(modelBuilder, MessageProtocol);

    /// <summary>The version marker, which is all that the store check reads from a migration's model.</summary>
    internal static void BuildVersionModel(ModelBuilder modelBuilder, int messageProtocol) => modelBuilder.Entity(typeof(StoreVersionEntity).FullName!, b =>
    {
        b.Property<int>(nameof(StoreVersionEntity.Id)).HasColumnType("integer");
        b.Property<int>(nameof(StoreVersionEntity.StoreSchema)).HasColumnType("integer");
        b.Property<int>(nameof(StoreVersionEntity.MessageProtocol)).HasColumnType("integer");
        b.Property<int>(nameof(StoreVersionEntity.JournalCodec)).HasColumnType("integer");
        b.HasKey(nameof(StoreVersionEntity.Id));
        b.ToTable("elsa_engine_store_version");
        b.HasData(new { Id = 1, ActorFoundationEfModule.StoreSchema, MessageProtocol = messageProtocol, ActorFoundationEfModule.JournalCodec });
    });
}

/// <summary>
/// The engine's module with <see cref="LaterMigration"/> added, so that the persistence tool generates its script as it does the
/// engine's own.
/// </summary>
internal sealed class LaterDbContext(DbContextOptions<LaterDbContext> options) : ActorFoundationDbContext(options), IEfMigrationPrecondition
{
    public const string ModuleName = "ActorFoundationLater";

    string? IEfMigrationPrecondition.GetScriptSql() => Database.ProviderName switch
    {
        EfProviderNames.SqlServer => ActorFoundationScriptPrecondition.SqlServer(this),
        EfProviderNames.MySql => ActorFoundationScriptPrecondition.MySql(this),
        _ => ActorFoundationScriptPrecondition.PostgreSql(this)
    };

    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder) =>
        optionsBuilder.ReplaceService<IMigrationsAssembly, WithLaterMigration>();

    // The script comes from the migrations, not from this model.
    protected override void ConfigureProvider(ModelBuilder modelBuilder) { }

#pragma warning disable EF1001 // Elsa's own migrations assembly extends the same EF type.
    private sealed class WithLaterMigration(
        ICurrentDbContext currentContext,
        IDbContextOptions options,
        IMigrationsIdGenerator idGenerator,
        IDiagnosticsLogger<DbLoggerCategory.Migrations> logger)
        : MigrationsAssembly(currentContext, options, idGenerator, logger)
    {
        public override IReadOnlyDictionary<string, TypeInfo> Migrations { get; } = new SortedDictionary<string, TypeInfo>(
            typeof(ActorFoundationDbContext).Assembly.DefinedTypes
                .Where(type => type.IsSubclassOf(typeof(Migration)) &&
                    type.GetCustomAttribute<DbContextAttribute>()?.ContextType == EngineContext(currentContext.Context.Database.ProviderName!))
                .Append(typeof(LaterMigration).GetTypeInfo())
                .ToDictionary(type => type.GetCustomAttribute<MigrationAttribute>()!.Id),
            StringComparer.Ordinal);

        private static Type EngineContext(string providerName) => providerName switch
        {
            EfProviderNames.SqlServer => typeof(ActorFoundationSqlServerDbContext),
            EfProviderNames.MySql => typeof(ActorFoundationMySqlDbContext),
            _ => typeof(ActorFoundationPostgreSqlDbContext)
        };
    }
#pragma warning restore EF1001
}
