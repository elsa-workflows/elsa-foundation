using System.Data.Common;
using Microsoft.Extensions.Configuration;

namespace Elsa.Persistence.EntityFramework;

/// <summary>
/// Where a first-party EF module connects when a host names neither a connection string nor a connection
/// name. Every module shares one connection by default, so a host configures
/// <c>ConnectionStrings:Elsa</c> once and overrides a module only when it deliberately splits storage. Two
/// modules pass a <c>defaultConnectionName</c> of their own — OpenTelemetry and the Elsa 3 import lane. They
/// use that entry when it exists, and otherwise a SQLite file of their own or, on a database server, the shared
/// connection.
/// </summary>
public static class EfConnectionDefaults
{
    public const string ConnectionName = "Elsa";
    public const string SqliteConnectionString = "Data Source=elsa.db";

    // What PostgreSQL, SQL Server and MySQL connection strings contain and a SQLite one cannot.
    private static readonly string[] ServerKeywords = ["Host", "Server", "Database", "Initial Catalog"];

    /// <summary>
    /// An explicit connection string wins, then a named <c>ConnectionStrings</c> entry, then the module's default entry,
    /// then the SQLite default file, or the shared entry for any other provider. A named entry that is missing or blank is
    /// refused rather than replaced by a default, because the host asked for that connection by name. A configured entry of a
    /// database server is refused for SQLite: the module then missed the host's provider. A PostgreSQL string gets the Npgsql
    /// defaults it does not set (<see cref="EfPostgresConnectionDefaults"/>) and the host-wide schema as its search path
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
        var sqlite = EfRelationalProviderBinding.Normalize(provider) == "sqlite";
        if (!string.IsNullOrWhiteSpace(connectionName))
            return Configured(connectionName) ??
                throw new InvalidOperationException($"{owner} EF connection '{connectionName}' was not found or was empty in ConnectionStrings.");

        if (Configured(defaultConnectionName) is { } connection)
            return connection;
        if (sqlite)
            return defaultSqliteConnectionString;
        return Configured(ConnectionName) ??
            throw new InvalidOperationException(
                $"{owner} EF requires ConnectionString or ConnectionName, or ConnectionStrings:{ConnectionName}, for a non-Sqlite provider.");

        string? Configured(string name)
        {
            var configured = configuration?.GetConnectionString(name);
            if (string.IsNullOrWhiteSpace(configured)) return null;
            return sqlite && NamesAServer(configured)
                ? throw new InvalidOperationException(
                    $"{owner} EF uses Sqlite, but ConnectionStrings:{name} names a database server. Set {EfHostProvider.ConfigurationKey} " +
                    $"to PostgreSql, SqlServer or MySql for every module of this host, or set Provider on the feature that stores {owner} data.")
                : configured;
        }
    }

    private static bool NamesAServer(string connectionString)
    {
        var settings = new DbConnectionStringBuilder { ConnectionString = connectionString };
        return ServerKeywords.Any(settings.ContainsKey);
    }
}
