using System.Reflection;
using System.Text;
using System.Text.Json;
using Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore;
using Elsa.Persistence.EntityFramework.Tooling;
using Xunit;

namespace Elsa.ActorFoundation.Store.Schema.Tests;

/// <summary>
/// The PostgreSQL script that <c>dotnet elsa persistence script</c> writes, run with <c>psql</c> as a deployment pipeline runs it.
/// Npgsql would hide a statement that runs before the transaction: it sends the whole file at once, and PostgreSQL then takes the
/// earlier statements into the transaction.
/// </summary>
public sealed class GeneratedScriptTests(PsqlServer server) : IClassFixture<PsqlServer>
{
    private const string History = "\"__EFMigrationsHistory_ElsaActorFoundation\"";
    private const string UnknownMigration = "has migrations this script does not know";
    private const string OtherVersion = "store has version";

    [SkippableFact]
    public async Task It_creates_the_store_and_a_second_run_changes_nothing()
    {
        var database = await server.CreateDatabaseAsync();
        var script = await ScriptAsync();

        Assert.Equal((0, ""), await server.RunAsync(database, script));
        var created = await server.DumpAsync(database);
        Assert.Contains("elsa_engine_store_version", created, StringComparison.Ordinal);
        Assert.Equal((0, ""), await server.RunAsync(database, script));

        Assert.Equal(created, await server.DumpAsync(database));
    }

    /// <summary>The migrations create their tables in the first schema of the search path. A store in a later one is another store.</summary>
    [SkippableFact]
    public async Task It_creates_the_store_beside_an_incompatible_store_in_another_schema()
    {
        var (database, _) = await CreateStoreAsync("UPDATE \"elsa_engine_store_version\" SET \"MessageProtocol\" = \"MessageProtocol\" - 1");
        await UseEngineSchemaAsync(database);

        Assert.Equal((0, ""), await server.RunAsync(database, await ScriptAsync()));

        Assert.Contains("CREATE TABLE engine.elsa_engine_store_version", await server.DumpAsync(database), StringComparison.Ordinal);
    }

    [SkippableFact]
    public async Task It_does_not_take_the_version_marker_of_a_store_in_another_schema()
    {
        var (database, _) = await CreateStoreAsync("SELECT 1 WHERE false");
        await UseEngineSchemaAsync(database);
        Assert.Equal((0, ""), await server.RunAsync(database, await ScriptAsync()));
        Assert.Equal((0, ""), await server.RunAsync(database, "DROP TABLE engine.\"elsa_engine_store_version\";"));

        var (exitCode, error) = await server.RunAsync(database, await ScriptAsync());

        Assert.Equal(3, exitCode);
        Assert.Contains(OtherVersion, error, StringComparison.Ordinal);
    }

    /// <summary>The connection that runs the script knows nothing of the configured schema.</summary>
    [SkippableFact]
    public async Task It_creates_and_checks_the_store_in_a_configured_schema()
    {
        var (database, _) = await CreateStoreAsync("UPDATE \"elsa_engine_store_version\" SET \"MessageProtocol\" = \"MessageProtocol\" - 1");
        var script = await ScriptAsync("Engine");

        Assert.Equal((0, ""), await server.RunAsync(database, script));
        Assert.Equal((0, ""), await server.RunAsync(database, script));
        Assert.Contains("CREATE TABLE \"Engine\".\"elsa_engine_store_version\"", await server.DumpAsync(database), StringComparison.Ordinal);

        Assert.Equal((0, ""), await server.RunAsync(database, "DELETE FROM \"Engine\".\"elsa_engine_store_version\";"));
        var (exitCode, error) = await server.RunAsync(database, script);
        Assert.Equal(3, exitCode);
        Assert.Contains(OtherVersion, error, StringComparison.Ordinal);
    }

    [SkippableTheory]
    [InlineData($"DROP TABLE {History}", OtherVersion)]
    [InlineData($"DELETE FROM {History}", OtherVersion)]
    [InlineData($"DROP TABLE {History}; DROP TABLE \"elsa_engine_store_version\"", "already exists")]
    [InlineData($"UPDATE {History} SET \"MigrationId\" = '20261201000000_Initial'", UnknownMigration)]
    [InlineData($"INSERT INTO {History} VALUES ('20990101000000_Newer', '10.0.10')", UnknownMigration)]
    [InlineData("UPDATE \"elsa_engine_store_version\" SET \"MessageProtocol\" = \"MessageProtocol\" - 1", OtherVersion)]
    [InlineData("DELETE FROM \"elsa_engine_store_version\"", OtherVersion)]
    [InlineData("DROP TABLE \"elsa_engine_store_version\"", OtherVersion)]
    public async Task It_refuses_an_incompatible_store_and_changes_nothing(string damage, string reason)
    {
        var (database, before) = await CreateStoreAsync(damage);

        var (exitCode, error) = await server.RunAsync(database, await ScriptAsync());

        Assert.Equal(before, await server.DumpAsync(database));
        Assert.Equal(3, exitCode);
        Assert.Contains(reason, error, StringComparison.Ordinal);
    }

    /// <summary>Without <c>ON_ERROR_STOP</c>, psql runs every later statement and exits 0. The failed transaction must refuse them all.</summary>
    [SkippableFact]
    public async Task It_changes_nothing_when_psql_continues_after_the_refusal()
    {
        var (database, before) = await CreateStoreAsync($"DROP TABLE {History}");

        var (_, error) = await server.RunAsync(database, await ScriptAsync(), stopOnError: false);

        Assert.Equal(before, await server.DumpAsync(database));
        Assert.Contains(OtherVersion, error, StringComparison.Ordinal);
    }

    /// <summary>A valid store of the previous version has another marker than the script leaves, and is upgraded.</summary>
    [SkippableFact]
    public async Task It_upgrades_a_store_when_a_later_migration_moves_the_version_marker()
    {
        var (database, _) = await CreateStoreAsync("SELECT 1 WHERE false");
        var later = await LaterScriptAsync();

        Assert.Equal((0, ""), await server.RunAsync(database, later));
        var upgraded = await server.DumpAsync(database);
        Assert.Contains($"\t{LaterMigration.MessageProtocol}\t", upgraded, StringComparison.Ordinal);
        Assert.Equal((0, ""), await server.RunAsync(database, later));

        Assert.Equal(upgraded, await server.DumpAsync(database));
    }

    /// <summary>Each migration has its own transaction, so a check in the first one alone would let psql run the later migration.</summary>
    [SkippableFact]
    public async Task It_keeps_a_later_migration_from_running_when_psql_continues_after_the_refusal()
    {
        var (database, before) = await CreateStoreAsync("UPDATE \"elsa_engine_store_version\" SET \"MessageProtocol\" = \"MessageProtocol\" - 1");

        var (_, error) = await server.RunAsync(database, await LaterScriptAsync(), stopOnError: false);

        Assert.Equal(before, await server.DumpAsync(database));
        Assert.Contains(OtherVersion, error, StringComparison.Ordinal);
    }

    private async Task UseEngineSchemaAsync(string database) => Assert.Equal((0, ""), await server.RunAsync(database,
        $"CREATE SCHEMA engine; ALTER DATABASE {database} SET search_path = engine, public;"));

    private async Task<(string Database, string Dump)> CreateStoreAsync(string damage)
    {
        var database = await server.CreateDatabaseAsync();
        Assert.Equal((0, ""), await server.RunAsync(database, await ScriptAsync()));
        Assert.Equal((0, ""), await server.RunAsync(database, damage + ";"));
        return (database, await server.DumpAsync(database));
    }

    private static Task<string> ScriptAsync(string? schema = null) =>
        ScriptAsync(typeof(ActorFoundationEfModule).Assembly, ActorFoundationEfModule.ModuleName, schema);

    private static Task<string> LaterScriptAsync() => ScriptAsync(typeof(LaterDbContext).Assembly, LaterDbContext.ModuleName);

    private static async Task<string> ScriptAsync(Assembly assembly, string module, string? schema = null)
    {
        var name = assembly.GetName().Name!;
        var output = Directory.CreateTempSubdirectory("elsa-script-");
        try
        {
            using var request = new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(new
            {
                version = 1,
                command = "script",
                provider = "PostgreSql",
                schema,
                selection = new { kind = "modules", modules = new[] { module } },
                output = output.FullName,
                host = new { name = "tests", providerAgreement = "not-checked", environment = "Production" },
                engine = new { package = "Npgsql.EntityFrameworkCore.PostgreSQL", version = "0-test", source = "host-deps-file" },
                packages = new[] { new { assembly = name, id = name, version = "0-test", source = "host-deps-file" } }
            }));
            using var response = new MemoryStream();
            var exitCode = await EfToolingHost.RunAsync(request, response, [assembly]);
            Assert.True(exitCode == 0, Encoding.UTF8.GetString(response.ToArray()));
            return await File.ReadAllTextAsync(Assert.Single(output.GetFiles("*.sql")).FullName);
        }
        finally
        {
            output.Delete(recursive: true);
        }
    }
}
