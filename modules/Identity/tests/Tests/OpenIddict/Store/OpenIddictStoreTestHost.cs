using System.Text;
using System.Text.Json;
using Elsa.Foundation.Identity.OpenIddict.EntityFrameworkCore;
using Elsa.Persistence.EntityFrameworkCore;
using Elsa.Persistence.EntityFrameworkCore.Tooling;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using OpenIddict.Abstractions;
using Xunit;

namespace Elsa.Foundation.Identity.Tests.OpenIddict.Store;

/// <summary>
/// A node of the OpenIddict store as the host composes it, and its start, shared by the store's tests on SQLite and, linked
/// into the provider tests, on the native engines.
/// </summary>
internal static class OpenIddictStoreTestHost
{
    internal static IConfiguration DurableConfiguration(string databasePath, EfMigratePolicy policy = EfMigratePolicy.AutoMigrate) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["CShells:Shells:default:Features:FoundationIdentityOpenIddict:IsDevelopmentOrDemo"] = "false",
                ["CShells:Shells:default:Features:FoundationIdentityOpenIddict:ConnectionString"] = ConnectionTo(databasePath),
                [$"{EfMigrateOptions.SectionName}:{nameof(EfMigrateOptions.Policy)}"] = policy.ToString()
            })
            .Build();

    internal static string ConnectionTo(string databasePath) => $"Data Source={databasePath}";

    /// <summary>
    /// Clears the pool of the durable store at <paramref name="databasePath"/>, and no other: clearing every pool can dispose
    /// the native handle of a connection another test is opening (#2185).
    /// </summary>
    internal static void ClearStorePool(string databasePath) => SqliteConnection.ClearPool(new SqliteConnection(ConnectionTo(databasePath)));

    internal static ServiceProvider CreateProvider(IConfiguration configuration, Action<IServiceCollection>? configure = null)
    {
        var services = new ServiceCollection();
        services.AddSingleton(configuration);
        services.AddLogging();
        services.AddOpenIddictVendorStore(configuration);
        services.AddOpenIddictStoreEngines(configuration);
        services.AddOpenIddictStoreMigration();
        configure?.Invoke(services);
        return services.BuildServiceProvider();
    }

    /// <summary>What the host's start does to the store.</summary>
    internal static Task StartAsync(IServiceProvider provider) =>
        provider.GetRequiredService<OpenIddictStoreMigrator>().StartAsync(CancellationToken.None);

    /// <summary>Migrates the store as <c>dotnet elsa persistence apply</c> does in a host that carries it.</summary>
    /// <param name="schema">The schema the tool is told to put the host's modules in.</param>
    internal static async Task ApplyWithToolAsync(string provider, string connectionString, string? schema = null)
    {
        using var request = new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(new
        {
            Version = 1,
            Command = "apply",
            Provider = provider,
            Selection = new { Kind = "all" },
            Connection = connectionString,
            Schema = schema
        }, JsonSerializerOptions.Web));
        using var response = new MemoryStream();
        var exitCode = await EfToolingHost.RunAsync(request, response, [typeof(OpenIddictIdentityDbContext).Assembly]);
        Assert.True(exitCode == 0, Encoding.UTF8.GetString(response.ToArray()));
    }

    internal static async Task<string> CreateTokenAsync(IServiceProvider provider, string subject)
    {
        var manager = provider.GetRequiredService<IOpenIddictTokenManager>();
        var token = await manager.CreateAsync(new OpenIddictTokenDescriptor
        {
            Subject = subject,
            Type = OpenIddictConstants.TokenTypeHints.RefreshToken,
            Status = OpenIddictConstants.Statuses.Valid
        });
        return await manager.GetIdAsync(token)
               ?? throw new InvalidOperationException("OpenIddict did not assign an id to the created token.");
    }
}
