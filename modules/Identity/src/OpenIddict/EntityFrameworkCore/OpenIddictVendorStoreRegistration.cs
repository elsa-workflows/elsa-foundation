using Elsa.Foundation.Identity.OpenIddict;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using OpenIddict.EntityFrameworkCore;

namespace Elsa.Foundation.Identity.OpenIddict.EntityFrameworkCore;

/// <summary>
/// Host-composed wiring for OpenIddict's vendor Entity Framework Core store.
/// The OpenIddict feature itself remains provider-neutral and shell-composable; this host chooses the vendor
/// persistence implementation explicitly.
/// </summary>
internal static class OpenIddictVendorStoreRegistration
{
    internal static IServiceCollection AddOpenIddictVendorStore(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        services.Configure<OpenIddictIdentityOptions>(
            configuration.GetSection("CShells:Shells:default:Features:FoundationIdentityOpenIddict"));

        services.AddDbContext<OpenIddictIdentityDbContext>((serviceProvider, builder) =>
        {
            var identityOptions = serviceProvider.GetRequiredService<IOptions<OpenIddictIdentityOptions>>().Value;
            if (identityOptions.IsDevelopmentOrDemo)
            {
                builder.UseInMemoryDatabase("elsa-identity-openiddict");
                return;
            }

            builder.UseSqlite(
                identityOptions.ConnectionString ?? OpenIddictEntityFrameworkCoreDefaults.DefaultConnectionString,
                sqlite => sqlite
                    .MigrationsAssembly(typeof(OpenIddictIdentityDbContext).Assembly)
                    .MigrationsHistoryTable(
                        OpenIddictEntityFrameworkCoreDefaults.MigrationsHistoryTable,
                        OpenIddictIdentityDbContext.Schema));
        });

        services.AddOpenIddict()
            .AddCore(core => core.UseEntityFrameworkCore().UseDbContext<OpenIddictIdentityDbContext>());

        return services;
    }
}
