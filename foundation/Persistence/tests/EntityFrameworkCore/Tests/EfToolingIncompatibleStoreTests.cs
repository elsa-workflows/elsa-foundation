using System.Text.Json;
using Elsa.Persistence.EntityFrameworkCore;
using Elsa.Persistence.EntityFrameworkCore.SchemaFinalization;
using Elsa.Persistence.EntityFrameworkCore.Tests;
using Elsa.Persistence.EntityFrameworkCore.Tooling;
using Microsoft.EntityFrameworkCore;
using Xunit;

[assembly: EfModule(
    RefusingDbContext.Module,
    typeof(RefusingDbContext),
    HistoryModule = "ElsaRefusingTests",
    Sqlite = typeof(RefusingDbContext))]
[assembly: EfSchemaFamily(RefusingDbContext.Family, RefusingDbContext.Module, "1")]

namespace Elsa.Persistence.EntityFrameworkCore.Tests;

/// <summary>Every command that needs a module's current store says that the module cannot use the database, and not that the database failed.</summary>
public sealed class EfToolingIncompatibleStoreTests
{
    [Theory]
    [InlineData("validate")]
    [InlineData("post-migrate")]
    [InlineData("hold")]
    [InlineData("release")]
    [InlineData("status")]
    public async Task A_command_names_the_module_that_cannot_use_the_database(string command)
    {
        await using var database = new TemporarySqliteDatabase("refusing");
        object? finalization = command switch
        {
            "hold" => new { family = RefusingDbContext.Family, reason = "canary", @operator = "ops" },
            "release" => new { family = RefusingDbContext.Family, @operator = "ops" },
            _ => null
        };
        using var request = new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(new
        {
            version = 1,
            command,
            provider = "Sqlite",
            selection = new { kind = "modules", modules = new[] { RefusingDbContext.Module } },
            connection = database.ConnectionString,
            finalization
        }));
        using var response = new MemoryStream();

        var exitCode = await EfToolingHost.RunAsync(request, response, [typeof(RefusingDbContext).Assembly]);

        using var document = JsonDocument.Parse(response.ToArray());
        var error = document.RootElement.GetProperty("error");
        Assert.Equal("incompatible-store", error.GetProperty("code").GetString());
        Assert.Equal(EfToolingExitCode.NegativeResult, exitCode);
        var detail = Assert.Single(error.GetProperty("details").EnumerateArray()).GetString();
        Assert.Contains(RefusingDbContext.Module, detail, StringComparison.Ordinal);
        Assert.Contains(RefusingDbContext.Reason, detail, StringComparison.Ordinal);
    }
}

/// <summary>A module with a schema family that refuses every database.</summary>
internal sealed class RefusingDbContext(DbContextOptions<RefusingDbContext> options) : DbContext(options), IEfMigrationPrecondition
{
    public const string Module = "Tests.Refusing";
    public const string Family = "Refusing";
    public const string Reason = "Another version created it. Use a new database.";

    public Task<string?> GetRefusalAsync(CancellationToken cancellationToken) => Task.FromResult<string?>(Reason);
}
