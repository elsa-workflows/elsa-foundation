using Elsa.Connections.Core;
using Elsa.Connections.Core.Management;
using Elsa.Connections.Core.Persistence;
using Elsa.Connections.Persistence.EntityFrameworkCore.DependencyInjection;
using Elsa.Persistence.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Elsa.Connections.Persistence.EntityFrameworkCore.ProviderTests;

[Collection(ConnectionsPostgreSqlContainerFixture.CollectionName)]
public sealed class ConnectionsPostgreSqlTests(ConnectionsPostgreSqlContainerFixture fixture)
{
    [SkippableFact]
    public async Task Migrations_restart_cas_and_reference_isolation_on_postgresql()
    {
        Skip.IfNot(fixture.IsAvailable, fixture.SkipReason);
        await ConnectionsProviderContract.RunAsync("PostgreSql", fixture.ConnectionString);
    }
}

[Collection(ConnectionsSqlServerContainerFixture.CollectionName)]
public sealed class ConnectionsSqlServerTests(ConnectionsSqlServerContainerFixture fixture)
{
    [SkippableFact]
    public async Task Migrations_restart_cas_and_reference_isolation_on_sql_server()
    {
        Skip.IfNot(fixture.IsAvailable, fixture.SkipReason);
        await ConnectionsProviderContract.RunAsync("SqlServer", fixture.ConnectionString);
    }
}

[Collection(ConnectionsMySqlContainerFixture.CollectionName)]
public sealed class ConnectionsMySqlTests(ConnectionsMySqlContainerFixture fixture)
{
    [SkippableFact]
    public async Task Migrations_restart_cas_and_reference_isolation_on_mysql()
    {
        Skip.IfNot(fixture.IsAvailable, fixture.SkipReason);
        await ConnectionsProviderContract.RunAsync("MySql", fixture.ConnectionString);
    }
}

internal static class ConnectionsProviderContract
{
    public static async Task RunAsync(string providerName, string connectionString)
    {
        var tenant = "Tenant-" + Guid.NewGuid().ToString("N");
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddConnectionsEntityFrameworkCore(new() { Provider = providerName, ConnectionString = connectionString });
        await using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        await using (var scope = provider.CreateAsyncScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<ConnectionsDbContext>();
            var binding = EfModuleBinding.For(typeof(ConnectionsDbContext));
            var relational = context.GetService<IDbContextOptions>().Extensions.OfType<RelationalOptionsExtension>().Single();
            Assert.Equal(binding.HistoryTableName, relational.MigrationsHistoryTableName);
            Assert.Same(typeof(ConnectionsDbContext).Assembly, relational.MigrationsAssemblyObject);
            Assert.Null(relational.MigrationsAssembly);
            await context.Database.MigrateAsync();
            Assert.Single(await context.Database.GetAppliedMigrationsAsync());
            var store = scope.ServiceProvider.GetRequiredService<IConnectionStore>();
            Assert.True((await store.GetCapabilitiesAsync()).IsDurable);
            Assert.True(await store.TryAddAsync(Document(tenant, "Mail", "shared")));
            Assert.False(await store.TryAddAsync(Document(tenant, "MAIL", "must-not-appear")));
            Assert.True(await store.TryAddAsync(Document(tenant.ToLowerInvariant(), "mail", "foreign")));
            Assert.Null(await store.FindAsync(tenant + " ", "mail"));
            Assert.True(await store.TryAddAsync(Document(tenant + " ", "mail", "padded-tenant")));
        }
        await using var firstScope = provider.CreateAsyncScope();
        await using var secondScope = provider.CreateAsyncScope();
        var first = firstScope.ServiceProvider.GetRequiredService<IConnectionStore>();
        var second = secondScope.ServiceProvider.GetRequiredService<IConnectionStore>();
        var winner = (await first.FindAsync(tenant, "mail"))!;
        var stale = (await second.FindAsync(tenant, "MAIL"))!;
        Assert.Equal(0, winner.State.Version);
        Assert.Equal("https://example.test", winner.Definition.Settings["endpoint"]);
        Assert.True(await first.IsSecretReferencedAsync(tenant, "SHARED"));
        Assert.False(await first.IsSecretReferencedAsync(tenant, "foreign"));
        Assert.False(await first.IsSecretReferencedAsync(tenant, "padded-tenant"));
        Assert.True(await first.IsSecretReferencedAsync(tenant + " ", "padded-tenant"));
        winner.State.Status = ConnectionStatuses.Revoked;
        winner.Definition.SecretFields["token"] = new() { SecretName = "winner" };
        await first.SaveAsync(winner);
        stale.Definition.SecretFields["token"] = new() { SecretName = "loser" };
        await Assert.ThrowsAsync<ConnectionConflictException>(async () => await second.SaveAsync(stale));
        Assert.True(await second.IsSecretReferencedAsync(tenant, "winner"));
        Assert.False(await second.IsSecretReferencedAsync(tenant, "shared"));
        Assert.False(await second.IsSecretReferencedAsync(tenant, "loser"));
        var restored = (await second.FindAsync(tenant, "mail"))!;
        Assert.Equal(1, restored.State.Version);
        Assert.Equal(ConnectionStatuses.Revoked, restored.State.Status);
        Assert.Single(await second.ListAsync(tenant, new() { TypeName = "HTTP", AuthScheme = "BEARER", Search = "MAIL" }));
        Assert.Empty(await second.ListAsync(tenant, new() { TypeName = "HTTP " }));
        Assert.Empty(await second.ListAsync(tenant, new() { AuthScheme = "BEARER " }));
        Assert.False(await first.TryDeleteAsync(tenant, "mail", new ConnectionRevision("", 0)));
        Assert.True(await first.TryDeleteAsync(tenant, "mail", new ConnectionRevision("", 1)));
        Assert.False(await second.IsSecretReferencedAsync(tenant, "winner"));
        Assert.True(await second.IsSecretReferencedAsync(tenant.ToLowerInvariant(), "foreign"));
        await Assert.ThrowsAsync<ConnectionConflictException>(async () => await second.SaveAsync(restored));
        Assert.True(await second.DeleteAsync(tenant.ToLowerInvariant(), "mail"));
        Assert.True(await second.DeleteAsync(tenant + " ", "mail"));
        foreach (var (oldIdentity, newIdentity) in new[]
                 { ("old-incarnation", "new-incarnation"), ("ordinal-id", "ORDINAL-ID"), ("", "adopted-incarnation") })
        {
            var name = "recreated-" + Guid.NewGuid().ToString("N");
            var original = Document(tenant, name, "stale-secret");
            original.Definition.IncarnationId = oldIdentity;
            Assert.True(await first.TryAddAsync(original));
            var prior = (await second.FindAsync(tenant, name))!;
            Assert.True(await first.DeleteAsync(tenant, name));
            var replacement = Document(tenant, name, "replacement-secret");
            replacement.Definition.IncarnationId = newIdentity;
            Assert.True(await first.TryAddAsync(replacement));
            Assert.Equal(prior.State.Version, replacement.State.Version);
            prior.Definition.DisplayName = "Stale overwrite";
            await Assert.ThrowsAsync<ConnectionConflictException>(() => second.SaveAsync(prior).AsTask());
            Assert.False(await second.TryDeleteAsync(tenant, name, prior.GetRevision()));
            var retained = (await first.FindAsync(tenant, name))!;
            Assert.Equal(newIdentity, retained.Definition.IncarnationId);
            Assert.Equal(replacement.State.Version, retained.State.Version);
            Assert.True(await second.IsSecretReferencedAsync(tenant, "replacement-secret"));
            Assert.False(await second.IsSecretReferencedAsync(tenant, "stale-secret"));
            retained.Definition.IncarnationId = "forged-incarnation";
            await Assert.ThrowsAsync<ConnectionConflictException>(() => second.SaveAsync(retained).AsTask());
            retained = (await first.FindAsync(tenant, name))!;
            retained.Definition.DisplayName = "Valid after refused reservation";
            await second.SaveAsync(retained);
            Assert.Equal("Valid after refused reservation", (await first.FindAsync(tenant, name))!.Definition.DisplayName);
            var current = (await first.FindAsync(tenant, name))!;
            Assert.True(await second.TryDeleteAsync(tenant, name, current.GetRevision()));
            Assert.False(await first.IsSecretReferencedAsync(tenant, "replacement-secret"));
        }
        var final = Document(tenant, "last-version", "final-reference");
        final.State.Version = int.MaxValue;
        final.Definition.IncarnationId = "at-limit";
        Assert.True(await first.TryAddAsync(final));
        Assert.False(await second.TryDeleteAsync(tenant, "last-version", new ConnectionRevision("AT-LIMIT", int.MaxValue)));
        Assert.True(await first.IsSecretReferencedAsync(tenant, "final-reference"));
        Assert.True(await second.TryDeleteAsync(tenant, "last-version", final.GetRevision()));
        Assert.False(await first.IsSecretReferencedAsync(tenant, "final-reference"));
        // Exercise the complete declared key sizes, including the reference PK on SQL Server.
        var longestTenant = new string('T', 256);
        var longestName = new string('n', 128);
        Assert.True(await second.TryAddAsync(Document(longestTenant, longestName, "maximum-key-reference")));
        Assert.NotNull(await second.FindAsync(longestTenant, longestName));
        Assert.True(await second.IsSecretReferencedAsync(longestTenant, "maximum-key-reference"));
        Assert.True(await second.TryDeleteAsync(longestTenant, longestName, new ConnectionRevision("", 0)));
    }

    private static ConnectionDocument Document(string tenant, string name, string secret) => new()
    {
        Definition = new()
        {
            TenantId = tenant, Name = name, DisplayName = name, TypeName = "http", AuthScheme = "bearer",
            Settings = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Endpoint"] = "https://example.test" },
            SecretFields = new Dictionary<string, ConnectionSecretField>(StringComparer.Ordinal) { ["token"] = new() { SecretName = secret } }
        },
        State = new() { CreatedAt = DateTimeOffset.UnixEpoch }
    };
}
