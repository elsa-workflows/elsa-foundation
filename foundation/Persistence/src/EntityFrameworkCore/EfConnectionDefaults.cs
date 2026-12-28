using System.Data.Common;
using Microsoft.Extensions.Configuration;

namespace Elsa.Persistence.EntityFrameworkCore;

/// <summary>
/// Where a first-party EF module connects when a host names neither a connection string nor a connection
/// name. Almost every module shares one connection by default, so a host configures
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
    private static readonly string[] ServerKeywords = ["Host", "Server", "Database", "Initial Catalog", "User ID"];

    /// <summary>
    /// An explicit connection string wins, then a named <c>ConnectionStrings</c> entry, then the module's default entry,
    /// then the SQLite default file, or the shared entry for any other provider. A named entry that is missing or blank is
    /// refused rather than replaced by a default, because the host asked for that connection by name. The connection of a
    /// database server is refused for SQLite: the module then missed its provider. A PostgreSQL string gets the Npgsql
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
        var engine = EfRelationalProviderBinding.Normalize(provider);
        if (engine == "sqlite" && NamesAServer(resolved))
            throw new InvalidOperationException(
                $"{owner} EF uses Sqlite, but its connection string is for a database server. Set {EfHostProvider.ConfigurationKey} to PostgreSql, " +
                "SqlServer or MySql for every module that names no Provider, or set the Provider of this module.");
        if (engine != "postgresql") return resolved;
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
            return Configured(connectionName) ??
                throw new InvalidOperationException($"{owner} EF connection '{connectionName}' was not found or was empty in ConnectionStrings.");

        if (Configured(defaultConnectionName) is { } connection)
            return connection;
        if (EfRelationalProviderBinding.Normalize(provider) == "sqlite")
            return defaultSqliteConnectionString;
        return Configured(ConnectionName) ??
            throw new InvalidOperationException(
                $"{owner} EF requires ConnectionString or ConnectionName, or ConnectionStrings:{ConnectionName}, for a non-Sqlite provider.");

        string? Configured(string name)
        {
            var configured = configuration?.GetConnectionString(name);
            return string.IsNullOrWhiteSpace(configured) ? null : configured;
        }
    }

    private static bool NamesAServer(string connectionString)
    {
        var settings = new DbConnectionStringBuilder { ConnectionString = connectionString };
        return ServerKeywords.Any(settings.ContainsKey);
    }
}
