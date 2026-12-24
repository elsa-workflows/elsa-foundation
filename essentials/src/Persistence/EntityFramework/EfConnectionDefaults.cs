using Microsoft.Extensions.Configuration;

namespace Elsa.Persistence.EntityFramework;

/// <summary>
/// Where a first-party EF module connects when a host names neither a connection string nor a connection
/// name. Almost every module shares one connection by default, so a host configures
/// <c>ConnectionStrings:Elsa</c> once and overrides a module only when it deliberately splits storage. Two
/// modules pass a <c>defaultConnectionName</c> of their own instead — OpenTelemetry and the Elsa 3 import
/// lane — so a host that wants them in the shared database names <c>Elsa</c> on those features rather than
/// relying on this fallback.
/// </summary>
public static class EfConnectionDefaults
{
    public const string ConnectionName = "Elsa";
    public const string SqliteConnectionString = "Data Source=elsa.db";

    /// <summary>
    /// An explicit connection string wins, then a named <c>ConnectionStrings</c> entry, then the module's default entry,
    /// then the SQLite default file. A named entry that is missing or blank is refused rather than replaced by a
    /// default, because the host asked for that connection by name. A PostgreSQL string gets the Npgsql defaults it does not
    /// set (<see cref="EfPostgresConnectionDefaults"/>) and the host-wide schema as its search path
    /// (<see cref="EfPostgresSearchPath"/>), so every module resolving one string resolves the same one.
    /// </summary>
    public static string ResolveConnectionString(
        IServiceProvider services,
        string owner,
        string provider,
        string? connectionString,
        string? connectionName,
        string defaultConnectionName = ConnectionName,
        string defaultSqliteConnectionString = SqliteConnectionString)
    {
        var resolved = Resolve(services, owner, provider, connectionString, connectionName, defaultConnectionName, defaultSqliteConnectionString);
        if (EfRelationalProviderBinding.Normalize(provider) != "postgresql") return resolved;
        var connection = EfPostgresConnectionDefaults.Apply(resolved);
        return EfSchema.Resolve(services, owner, provider, schema: null) is { } schema ? EfPostgresSearchPath.Apply(connection, schema) : connection;
    }

    private static string Resolve(
        IServiceProvider services,
        string owner,
        string provider,
        string? connectionString,
        string? connectionName,
        string defaultConnectionName = ConnectionName,
        string defaultSqliteConnectionString = SqliteConnectionString)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(owner);
        if (!string.IsNullOrWhiteSpace(connectionString))
            return connectionString;

        var configuration = (IConfiguration?)services.GetService(typeof(IConfiguration));
        if (!string.IsNullOrWhiteSpace(connectionName))
        {
            var named = configuration?.GetConnectionString(connectionName);
            return string.IsNullOrWhiteSpace(named)
                ? throw new InvalidOperationException($"{owner} EF connection '{connectionName}' was not found or was empty in ConnectionStrings.")
                : named;
        }

        var fallback = configuration?.GetConnectionString(defaultConnectionName);
        if (!string.IsNullOrWhiteSpace(fallback))
            return fallback;
        if (EfRelationalProviderBinding.Normalize(provider) == "sqlite")
            return defaultSqliteConnectionString;
        throw new InvalidOperationException(
            $"{owner} EF requires ConnectionString or ConnectionName, or ConnectionStrings:{defaultConnectionName}, for a non-Sqlite provider.");
    }
}
