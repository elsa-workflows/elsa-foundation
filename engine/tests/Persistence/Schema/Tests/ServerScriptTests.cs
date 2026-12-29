using Xunit;

namespace Elsa.Workflows.Engine.Persistence.Schema.Tests;

/// <summary>
/// The scripts for SQL Server and MySQL, run with <c>sqlcmd</c> and <c>mysql</c> without any of their safety options, because a
/// deployment pipeline may pass none.
/// </summary>
[Collection(nameof(TestServers))]
public sealed class ServerScriptTests(TestServers servers)
{
    public static IEnumerable<object[]> IncompatibleStores =>
        from provider in new[] { "SqlServer", "MySql" }
        from difference in StoreDamage.All
        select new object[] { provider, difference };

    [SkippableTheory]
    [InlineData("SqlServer")]
    [InlineData("MySql")]
    public async Task It_creates_the_store_and_a_second_run_changes_nothing(string provider)
    {
        var (database, created) = await CreateStoreAsync(provider);
        Assert.Contains("elsa_engine_store_version", created);

        await SucceedsAsync(database, await GeneratedScript.WriteAsync(provider));

        Assert.Equal(created, await database.DescribeAsync());
    }

    [SkippableTheory]
    [MemberData(nameof(IncompatibleStores))]
    public async Task It_refuses_an_incompatible_store_and_changes_nothing(string provider, string difference)
    {
        var (database, _) = await CreateStoreAsync(provider);
        await database.ExecuteAsync(StoreDamage.Sql(difference));
        var before = await DescribeAsync(database);

        // A script with a migration to apply, so that a check that lets it through would leave a trace.
        var (exitCode, output) = await servers.RunScriptAsync(database, await GeneratedScript.WriteWithLaterMigrationAsync(provider));

        Assert.NotEqual(0, exitCode);
        // On MySQL, the script first finds tables that no migration accounts for.
        var unaccounted = provider == "MySql" && (difference is StoreDamage.NoHistory or StoreDamage.OtherHistory);
        Assert.Contains(unaccounted ? "Nothing was changed" : "Use a new database", output, StringComparison.Ordinal);
        Assert.Equal(before, await DescribeAsync(database));
    }

    /// <summary>A valid store of the previous version has another marker than the script leaves, and is upgraded.</summary>
    [SkippableTheory]
    [InlineData("SqlServer")]
    [InlineData("MySql")]
    public async Task It_upgrades_a_store_when_a_later_migration_moves_the_version_marker(string provider)
    {
        var (database, _) = await CreateStoreAsync(provider);
        var later = await GeneratedScript.WriteWithLaterMigrationAsync(provider);

        await SucceedsAsync(database, later);
        await SucceedsAsync(database, later);

        Assert.Contains($"version {LaterMigration.MessageProtocol}", await DescribeAsync(database));
    }

    [SkippableFact]
    public async Task It_refuses_a_SQL_Server_database_without_the_settings_of_the_engine()
    {
        var database = await servers.CreateAsync("SqlServer");
        await database.ExecuteAsync($"ALTER DATABASE [{database.Name}] SET READ_COMMITTED_SNAPSHOT OFF; ALTER DATABASE [{database.Name}] SET ALLOW_SNAPSHOT_ISOLATION OFF");
        var script = await GeneratedScript.WriteAsync("SqlServer");

        var (exitCode, output) = await servers.RunScriptAsync(database, script);

        Assert.NotEqual(0, exitCode);
        var commands = $"ALTER DATABASE [{database.Name}] SET READ_COMMITTED_SNAPSHOT ON; ALTER DATABASE [{database.Name}] SET ALLOW_SNAPSHOT_ISOLATION ON;";
        Assert.Contains(commands, output.ReplaceLineEndings(""), StringComparison.Ordinal);
        Assert.Empty(await database.DescribeAsync());

        await database.ExecuteAsync(commands);
        await SucceedsAsync(database, script);
    }

    private async Task<(TestDatabase Database, string[] Created)> CreateStoreAsync(string provider)
    {
        var database = await servers.CreateAsync(provider);
        await SucceedsAsync(database, await GeneratedScript.WriteAsync(provider));
        return (database, await database.DescribeAsync());
    }

    private async Task SucceedsAsync(TestDatabase database, string script)
    {
        var (exitCode, output) = await servers.RunScriptAsync(database, script);
        Assert.True(exitCode == 0, output);
    }

    /// <summary>The tables, the migration history and the store's version.</summary>
    private static async Task<string[]> DescribeAsync(TestDatabase database) =>
    [
        .. await database.DescribeAsync(),
        .. await database.RowsAsync("""SELECT CONCAT('version ', "MessageProtocol") FROM "elsa_engine_store_version" """)
    ];
}
