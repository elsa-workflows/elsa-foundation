using System.Data.Common;
using Elsa.Persistence.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Elsa.Persistence.EntityFrameworkCore.Tests;

public sealed class EfConnectionDefaultsTests
{
    [Fact]
    public void An_explicit_connection_string_wins_over_every_configured_entry()
    {
        var services = Configured(("Named", "Data Source=named.db"), (EfConnectionDefaults.ConnectionName, "Data Source=default.db"));

        Assert.Equal("Data Source=explicit.db", Resolve(services, "Sqlite", "Data Source=explicit.db", "Named"));
    }

    [Fact]
    public void A_named_entry_wins_over_the_default_entry()
    {
        var services = Configured(("Named", "Data Source=named.db"), (EfConnectionDefaults.ConnectionName, "Data Source=default.db"));

        Assert.Equal("Data Source=named.db", Resolve(services, "SqlServer", null, "Named"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    public void A_missing_or_blank_named_entry_is_refused_instead_of_falling_back_to_a_default(string? configured)
    {
        var services = Configured(("Missing", configured), (EfConnectionDefaults.ConnectionName, "Data Source=default.db"));

        var exception = Assert.Throws<InvalidOperationException>(() => Resolve(services, "Sqlite", null, "Missing"));
        Assert.Equal("Test EF connection 'Missing' was not found or was empty in ConnectionStrings.", exception.Message);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    public void The_default_entry_is_used_when_no_connection_is_named(string? connectionName)
    {
        var services = Configured((EfConnectionDefaults.ConnectionName, "Data Source=default.db"));

        // A PostgreSQL string also gets the Npgsql defaults it does not set (#6350).
        Assert.Equal(EfPostgresConnectionDefaults.Apply("Data Source=default.db"), Resolve(services, "PostgreSql", " ", connectionName));
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public void A_blank_default_entry_falls_through_to_the_sqlite_file(string configured)
    {
        var services = Configured((EfConnectionDefaults.ConnectionName, configured));

        Assert.Equal(EfConnectionDefaults.SqliteConnectionString, Resolve(services, "Sqlite", null, null));
    }

    [Fact]
    public void A_module_default_entry_and_sqlite_file_replace_the_shared_defaults()
    {
        var configured = Configured(("Module", "Data Source=module.db"), (EfConnectionDefaults.ConnectionName, "Data Source=shared.db"));

        Assert.Equal("Data Source=module.db", EfConnectionDefaults.ResolveConnectionString(configured, "Test", "Sqlite", null, null, "Module", "Data Source=module-file.db"));
        Assert.Equal("Data Source=module-file.db", EfConnectionDefaults.ResolveConnectionString(Configured(), "Test", "Sqlite", null, null, "Module", "Data Source=module-file.db"));
    }

    [Fact]
    public void OpenTelemetry_keeps_its_private_sqlite_file_when_only_the_shared_connection_is_configured()
    {
        var configured = Configured((EfConnectionDefaults.ConnectionName, "Data Source=shared.db"));

        Assert.Equal("Data Source=elsa-opentelemetry.db", EfConnectionDefaults.ResolveConnectionString(
            configured, "OpenTelemetry", "Sqlite", null, null, "ElsaOpenTelemetry", "Data Source=elsa-opentelemetry.db"));
        Assert.Equal("Data Source=shared.db", EfConnectionDefaults.ResolveConnectionString(
            configured, "OpenTelemetry", "Sqlite", null, EfConnectionDefaults.ConnectionName, "ElsaOpenTelemetry", "Data Source=elsa-opentelemetry.db"));
    }

    [Theory]
    [InlineData("")]
    [InlineData(";Options=;Search Path=public")]
    [InlineData(";searchpath=app,public;Search Path=other")]
    public void A_PostgreSql_connection_has_only_the_host_wide_schema_on_its_search_path(string settings)
    {
        var connection = "Host=db;Password='a;b'" + settings;
        var services = new ConfigurationServices(new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { [EfSchema.ConfigurationKey] = "Elsa" }).Build());

        var resolved = Resolve(services, "PostgreSql", connection, null);

        // The later of two assignments wins, and what the string sets besides stays.
        Assert.StartsWith(connection, resolved, StringComparison.Ordinal);
        var builder = new DbConnectionStringBuilder { ConnectionString = resolved };
        var paths = builder.Keys.Cast<string>().Where(key => key.StartsWith("search", StringComparison.OrdinalIgnoreCase)).ToArray();
        Assert.NotEmpty(paths);
        Assert.All(paths, key => Assert.Equal("\"Elsa\"", builder[key]));
        Assert.Equal(connection, Resolve(services, "SqlServer", connection, null));
    }

    [Fact]
    public void A_module_with_a_default_entry_of_its_own_uses_the_shared_connection_on_a_database_server()
    {
        var configured = Configured((EfConnectionDefaults.ConnectionName, "Server=shared"));

        Assert.Equal("Server=shared", EfConnectionDefaults.ResolveConnectionString(
            configured, "Test", "SqlServer", null, null, "Module", "Data Source=module-file.db"));
    }

    /// <summary>A module that missed its provider says which settings can name one, and never shows the connection.</summary>
    [Theory]
    [InlineData("Host=db;Password=canary")]
    [InlineData("Server=db;Password=canary")]
    [InlineData("Data Source=db;Initial Catalog=elsa;Password=canary")]
    [InlineData("Data Source=db;User ID=elsa;Password=canary")]
    public void A_sqlite_module_is_refused_the_connection_of_a_database_server(string connection)
    {
        AssertRefused(Configured((EfConnectionDefaults.ConnectionName, connection)), null, null);
        AssertRefused(Configured(("Named", connection)), null, "Named");
        AssertRefused(Configured(), connection, null);

        static void AssertRefused(IServiceProvider services, string? connectionString, string? connectionName) =>
            Assert.Equal(
                "Test EF uses Sqlite, but its connection string is for a database server. Set Elsa:Persistence:EntityFramework:Provider to PostgreSql, " +
                "SqlServer or MySql for every module that names no Provider, or set the Provider of this module.",
                Assert.Throws<InvalidOperationException>(() => Resolve(services, "Sqlite", connectionString, connectionName)).Message);
    }

    [Fact]
    public void A_non_sqlite_provider_without_a_connection_is_refused()
    {
        var exception = Assert.Throws<InvalidOperationException>(() => Resolve(new ConfigurationServices(null), "MySql", null, null));

        Assert.Equal("Test EF requires ConnectionString or ConnectionName, or ConnectionStrings:Elsa, for a non-Sqlite provider.", exception.Message);
    }

    private static string Resolve(IServiceProvider services, string provider, string? connectionString, string? connectionName) =>
        EfConnectionDefaults.ResolveConnectionString(services, "Test", provider, connectionString, connectionName);

    private static ConfigurationServices Configured(params (string Name, string? Value)[] connections) =>
        new(new ConfigurationBuilder()
            .AddInMemoryCollection(connections.Select(connection =>
                new KeyValuePair<string, string?>($"ConnectionStrings:{connection.Name}", connection.Value)))
            .Build());
}
