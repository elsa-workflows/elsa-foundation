using System.Reflection;

namespace Elsa.Persistence.EntityFrameworkCore;

/// <summary>
/// What <see cref="EfModuleCatalog.Discover"/> read off one <see cref="EfModuleAttribute"/> declaration,
/// plus the assembly that declared it.
/// </summary>
public sealed record EfModuleDescriptor(
    string Name,
    Type ContextType,
    string HistoryModule,
    Type? Sqlite,
    Type? SqlServer,
    Type? PostgreSql,
    Type? MySql,
    IReadOnlyList<string> DependsOn,
    IReadOnlyList<Type> PostMigration,
    Assembly Assembly,
    string? DisplayName = null,
    string DefaultConnectionName = EfConnectionDefaults.ConnectionName,
    string DefaultSqliteConnectionString = EfConnectionDefaults.SqliteConnectionString)
{
    /// <inheritdoc cref="EfModuleAttribute.FixedSchema"/>
    public string? FixedSchema { get; init; }

    /// <inheritdoc cref="EfModuleAttribute.ConnectsItself"/>
    public bool ConnectsItself { get; init; }

    /// <summary>The frozen migrations-history table this module's host actually uses.</summary>
    public string HistoryTableName => EfMigrationsHistory.TableName(HistoryModule);

    /// <summary>The operator-facing name a binding reports in errors: <see cref="DisplayName"/> when the module set one, otherwise <see cref="Name"/>.</summary>
    public string Owner => DisplayName ?? Name;

    /// <summary>The provider-derived context <paramref name="provider"/> selects, or <c>null</c> when this module does not support it.</summary>
    public Type? ProviderContext(string provider) =>
        EfRelationalProviderBinding.Select(provider, Name, Sqlite, SqlServer, PostgreSql, MySql);

    /// <summary>
    /// The provider-derived context <paramref name="provider"/> selects. A <c>null</c> provider property on the
    /// descriptor means that provider is unsupported for this module, so this throws a clear
    /// <see cref="NotSupportedException"/> naming the module and the provider rather than handing back <c>null</c>.
    /// </summary>
    public Type RequireProviderContext(string provider) =>
        ProviderContext(provider) ?? throw new NotSupportedException(
            $"Module '{Name}' does not support the {EfRelationalProviderBinding.Normalize(provider)} provider.");
}
