using Elsa.Weaver.Persistence.EntityFrameworkCore;
using Elsa.Agent.Persistence.EntityFrameworkCore;
using System.Reflection;
using Elsa.Activities.Design.Persistence.EntityFrameworkCore;
using Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore;
using Elsa.Cluster.EntityFrameworkCore;
using Elsa.Connections.Persistence.EntityFrameworkCore;
using Elsa.Decisions.Persistence.EntityFrameworkCore;
using Elsa.Diagnostics.OpenTelemetry.Persistence.EntityFrameworkCore;
using Elsa.Diagnostics.StructuredLogs.Persistence.EntityFrameworkCore;
using Elsa.Foundation.DataProtection.EntityFrameworkCore;
using Elsa.Foundation.Identity.Persistence.EntityFrameworkCore;
using Elsa.Foundation.Identity.ExternalAuthentication.Persistence.EntityFrameworkCore;
using Elsa.Persistence.EntityFramework;
using Elsa.Secrets.Persistence.EntityFrameworkCore;
using Elsa.Studio.Preferences.Persistence.EntityFrameworkCore;
using Elsa.Workflows.Design.Persistence.EntityFrameworkCore;
using Elsa.Workflows.Publishing.Persistence.EntityFrameworkCore;
using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore;
using Elsa3.Activities.Design.Import.Persistence.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace Elsa.Persistence.EntityFrameworkCore.Migrations.Tests;

/// <summary>Every provider-derived context declared by a first-party EF module.</summary>
internal static class ModuleContextCatalog
{
    public static readonly string[] Providers = ["Sqlite", "SqlServer", "PostgreSql", "MySql"];

    // One anchor per module assembly; a module that gains a context is found without further edits.
    internal static readonly Assembly[] Modules =
    [
        typeof(ActivitiesDesignDbContext).Assembly,
        typeof(ActorFoundationDbContext).Assembly,
        typeof(WeaverDbContext).Assembly,
        typeof(ClusterMembershipDbContext).Assembly,
        typeof(ConnectionsDbContext).Assembly,
        typeof(DecisionsEfModule).Assembly,
        typeof(AgentDbContext).Assembly,
        typeof(DataProtectionKeysDbContext).Assembly,
        typeof(OpenTelemetryDbContext).Assembly,
        typeof(StructuredLogsDbContext).Assembly,
        typeof(IdentityIamDbContext).Assembly,
        typeof(ExternalAuthenticationDbContext).Assembly,
        typeof(SecretsDbContext).Assembly,
        typeof(StudioPreferencesDbContext).Assembly,
        typeof(WorkflowsDesignDbContext).Assembly,
        typeof(PublishingSnapshotReviewDbContext).Assembly,
        typeof(RuntimeDbContext).Assembly,
        typeof(Elsa3ImportDbContext).Assembly
    ];


    /// <summary>
    /// Every first-party module's declared migrations-history table, read from the module class itself
    /// rather than derived, so these are the names a deployed host actually uses. Keyed on the member and
    /// not on the type name: <c>EfOpenTelemetryModule</c> puts its <c>Ef</c> in front, so a name filter
    /// silently skips it.
    /// </summary>
    public static IReadOnlyList<(Assembly Assembly, string Module, string Table)> DeclaredHistoryTables() => Modules
        .SelectMany(assembly => assembly.GetTypes())
        .Where(type => type is { IsAbstract: true, IsSealed: true, IsPublic: true })
        .Select(type => (Type: type, Member: (MemberInfo?)type.GetProperty("HistoryTableName", BindingFlags.Public | BindingFlags.Static)
                                             ?? type.GetField("HistoryTableName", BindingFlags.Public | BindingFlags.Static)))
        .Where(candidate => candidate.Member is not null)
        .Select(candidate => (
            candidate.Type.Assembly,
            Module: candidate.Type.Name,
            Table: (string)(candidate.Member switch
            {
                PropertyInfo property => property.GetValue(null),
                FieldInfo field => field.GetValue(null),
                _ => null
            })!))
        .OrderBy(row => row.Module, StringComparer.Ordinal)
        .ToArray();

    /// <summary>
    /// The modules that declare ordinal comparison — a binary collation per column (#1837) and the matching
    /// change-tracker comparer (#1855) — by the prefix their context names share. The six contexts outside this
    /// list declare neither half and are tracked by #1860, so it is also the control both suites lean on.
    /// </summary>
    public static readonly string[] OrdinalModules =
    [
        "ExternalAuthentication", "ActivitiesDesign", "ActorFoundation", "ClusterMembership", "Connections", "Decisions", "Elsa3Import", "IdentityIam", "IdentityProviderConfiguration",
        "PublishingSnapshotReview", "Secrets", "Agent", "Weaver", "WorkflowsDesign"
    ];

    public static bool DeclaresOrdinal(Type context) =>
        OrdinalModules.Any(module => context.Name.StartsWith(module, StringComparison.Ordinal));

    public static IReadOnlyList<Type> Contexts(string provider) => Modules
        .SelectMany(assembly => assembly.GetTypes())
        .Where(type => type is { IsAbstract: false } && typeof(DbContext).IsAssignableFrom(type) &&
                       type.Name.EndsWith(provider + "DbContext", StringComparison.Ordinal))
        .OrderBy(type => type.FullName, StringComparer.Ordinal)
        .ToArray();

    public static IReadOnlyList<Type> AllContexts() => Providers.SelectMany(Contexts).ToArray();

    public static string ProviderOf(Type context) =>
        Providers.Single(provider => context.Name.EndsWith(provider + "DbContext", StringComparison.Ordinal));

    // Read once, not re-derived per lookup: the same descriptors EfModuleBinding.For reads off each
    // module's [EfModule] declaration.
    private static readonly IReadOnlyList<EfModuleDescriptor> Descriptors = EfModuleCatalog.Discover(Modules);

    /// <summary>
    /// Each module context keeps its own history table, so modules can share one database. Read from the
    /// module's declared <see cref="EfModuleDescriptor.HistoryModule"/> rather than re-derived from the
    /// context class name, which is what let this catalog compute <c>__EFMigrationsHistory_Runtime</c>
    /// while the host actually uses <c>__EFMigrationsHistory_ElsaRuntime</c> (#1872).
    /// </summary>
    public static string HistoryTable(Type context) => Descriptor(context).HistoryTableName;

    private static EfModuleDescriptor Descriptor(Type context) =>
        Descriptors.First(descriptor => descriptor.ProviderContext(ProviderOf(context)) == context);

    /// <summary>A connection string the provider parses but nothing ever opens; building a model needs no database.</summary>
    public static string PlaceholderConnection(string provider) => provider switch
    {
        "Sqlite" => "Data Source=:memory:",
        "SqlServer" => "Server=localhost;Database=elsa;TrustServerCertificate=True",
        "PostgreSql" => "Host=localhost;Database=elsa",
        "MySql" => "Server=localhost;Database=elsa",
        _ => throw new ArgumentOutOfRangeException(nameof(provider))
    };

    public static DbContext Create(Type context, string connectionString, Action<DbContextOptionsBuilder>? configure = null, string? schema = null)
    {
        var builder = (DbContextOptionsBuilder)Activator.CreateInstance(typeof(DbContextOptionsBuilder<>).MakeGenericType(context))!;
        EfRelationalProviderBinding.Use(builder, ProviderOf(context), connectionString, HistoryTable(context), context.Assembly.GetName().Name, schema);
        // The design modules' contexts always carry the shared schema-version interceptor, and EF builds an internal
        // service provider per distinct set of such interceptors. Every context built here carries it too, so building
        // every module in every configuration stays within EF's limit of twenty providers per process.
        EfSchemaVersionMaterializationInterceptor.EnsureAdded(builder);
        configure?.Invoke(builder);
        return (DbContext)Activator.CreateInstance(context, builder.Options)!;
    }

    /// <summary>Applies every module's migrations to one database, then proves each is current and isolated.</summary>
    /// <param name="schema">Where the modules go, except one that <see cref="EfModuleAttribute.ConnectsItself"/>: no host and no command gives that one a schema.</param>
    /// <param name="hosts">How many hosts apply the migrations at the same time.</param>
    public static async Task InstallAllAsync(string provider, string connectionString, string? schema = null, int hosts = 1)
    {
        var contexts = Contexts(provider);
        await Task.WhenAll(Enumerable.Range(0, hosts).Select(_ => Task.Run(async () =>
        {
            foreach (var type in contexts)
            {
                await using var context = Open(type);
                await EfDatabaseMigrator.ApplyAsync(context, EfRelationalProviderBinding.ExpectedProviderName(provider), EfMigratePolicy.AutoMigrate);
            }
        })));

        foreach (var type in contexts)
        {
            await using var context = Open(type);
            await EfDatabaseMigrator.ApplyAsync(context, EfRelationalProviderBinding.ExpectedProviderName(provider), EfMigratePolicy.Validate);
            var applied = (await context.Database.GetAppliedMigrationsAsync()).ToArray();
            if (!applied.SequenceEqual(context.Database.GetMigrations()))
                throw new InvalidOperationException($"{type.Name} history does not match its own migration set: {string.Join(", ", applied)}.");
        }

        DbContext Open(Type type) => Create(type, connectionString, schema: Descriptor(type).ConnectsItself ? null : schema);
    }
}
