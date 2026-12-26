using System.Reflection;
using System.Text;
using System.Text.Json;
using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore;
using Elsa.Persistence.EntityFramework.Tooling;
using Xunit;

namespace Elsa.Workflows.Engine.Persistence.Schema.Tests;

/// <summary>The script that <c>dotnet elsa persistence script</c> writes for the engine.</summary>
internal static class GeneratedScript
{
    public static Task<string> WriteAsync(string provider, string? schema = null) =>
        WriteAsync(provider, typeof(ActorFoundationEfModule).Assembly, ActorFoundationEfModule.ModuleName, schema);

    /// <summary>The script of a build that also has <see cref="LaterMigration"/>.</summary>
    public static Task<string> WriteWithLaterMigrationAsync(string provider) =>
        WriteAsync(provider, typeof(LaterDbContext).Assembly, LaterDbContext.ModuleName, schema: null);

    private static async Task<string> WriteAsync(string provider, Assembly assembly, string module, string? schema)
    {
        var name = assembly.GetName().Name!;
        var output = Directory.CreateTempSubdirectory("elsa-script-");
        try
        {
            using var request = new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(new
            {
                version = 1,
                command = "script",
                provider,
                schema,
                selection = new { kind = "modules", modules = new[] { module } },
                output = output.FullName,
                host = new { name = "tests", providerAgreement = "not-checked", environment = "Production" },
                engine = new { package = EnginePackage(provider), version = "0-test", source = "host-deps-file" },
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

    private static string EnginePackage(string provider) => provider switch
    {
        "PostgreSql" => "Npgsql.EntityFrameworkCore.PostgreSQL",
        "SqlServer" => "Microsoft.EntityFrameworkCore.SqlServer",
        _ => "MySql.EntityFrameworkCore"
    };
}
