using CShells.Lifecycle;
using Elsa.Foundation.Identity.AspNetCoreIdentity.Seeding;
using Elsa.Persistence.Core.Contracts;
using Elsa.Persistence.Core.Models;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Elsa.Foundation.Identity.AspNetCoreIdentity.EntityFrameworkCore.Seeding;

/// <summary>Brings the stored roles in line with the settings before the shell serves requests, also when the settings have no roles left.</summary>
internal sealed class ConfiguredRoleSeeder(
    IServiceScopeFactory scopes,
    IOptions<AspNetCoreIdentityOptions> options,
    IReadOnlyList<ConfiguredRole> roles) : IShellInitializer
{
    public async Task InitializeAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<IPersistenceAccessContextBinder>().Bind(
            PersistenceAccessContext.Scoped(new PersistenceScope(options.Value.DefaultTenantId)));
        await scope.ServiceProvider.GetRequiredService<ConfiguredRoleConvergence>()
            .EnsureAsync(options.Value.DefaultTenantId, roles, cancellationToken);
    }
}
