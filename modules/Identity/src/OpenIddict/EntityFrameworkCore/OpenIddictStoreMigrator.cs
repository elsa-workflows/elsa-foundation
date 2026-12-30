using Elsa.Persistence.EntityFrameworkCore;
using Elsa.Persistence.EntityFrameworkCore.HostMigration;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Elsa.Foundation.Identity.OpenIddict.EntityFrameworkCore;

/// <summary>
/// Prepares the token store before a shell uses it, under the same <see cref="EfMigrateOptions"/> as every other Elsa store: it
/// applies the pending migrations, or refuses to go on without them under <see cref="EfMigratePolicy.Validate"/>. The in-memory demo
/// store has no migrations and is created.
/// </summary>
internal sealed class OpenIddictStoreMigrator(
    IServiceScopeFactory scopes,
    IOptions<OpenIddictStoreOptions> store,
    IOptions<EfMigrateOptions> options) : IHostedService, IElsaStoreMigration
{
    public bool HostOwned => true;

    public Task StartAsync(CancellationToken cancellationToken) => PrepareAsync(options.Value, cancellationToken);

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task MigrateAsync(CancellationToken cancellationToken) =>
        PrepareAsync(options.Value.WithPolicy(EfMigratePolicy.AutoMigrate), cancellationToken);

    private async Task PrepareAsync(EfMigrateOptions migrate, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<OpenIddictIdentityDbContext>();
        if (EfDatabaseMigrator.UsesMigrations(context))
            await EfDatabaseMigrator.ApplyAsync(
                context,
                EfRelationalProviderBinding.ExpectedProviderName(store.Value.EffectiveProvider),
                migrate,
                cancellationToken: cancellationToken);
        else
            await context.Database.EnsureCreatedAsync(cancellationToken);
    }
}

internal static class OpenIddictStoreMigrationExtensions
{
    /// <summary>
    /// A hosted service of the root container only. CShells copies the registrations into every shell, so a shell initializer would
    /// migrate the store again on each activation.
    /// </summary>
    internal static IServiceCollection AddOpenIddictStoreMigration(this IServiceCollection services)
    {
        services.AddEfMigrateOptions();
        services.AddSingleton<OpenIddictStoreMigrator>();
        services.AddHostedService(provider => provider.GetRequiredService<OpenIddictStoreMigrator>());
        services.AddSingleton<IElsaStoreMigration>(provider => provider.GetRequiredService<OpenIddictStoreMigrator>());
        return services;
    }
}
