using CShells.Lifecycle;
using Elsa.Expressions.Core.Contracts;
using Elsa.Foundation.Identity.Authorization;
using Elsa.Secrets.Core;
using Elsa.Secrets.Core.Management;
using Elsa.Secrets.Expressions;
using Elsa.Secrets.Management;
using Elsa.Secrets.Management.Create;
using Elsa.Secrets.Management.Delete;
using Elsa.Secrets.Management.Get;
using Elsa.Secrets.Management.List;
using Elsa.Secrets.Management.Revoke;
using Elsa.Secrets.Management.Rotate;
using Elsa.Secrets.Management.Test;
using Elsa.Secrets.Management.Update;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace Elsa.Secrets;

public static class SecretsServiceCollectionExtensions
{
    public static IServiceCollection AddSecrets(this IServiceCollection services, IConfiguration? configuration = null)
    {
        services.AddSecretsCore(configuration);
        services.TryAddScoped<ISecretCaller, HttpSecretCaller>();
        services.AddHttpContextAccessor();
        services.TryAddSingleton<NormalizedPrincipalValidator>();
        // The operations consume the host-selected record store, which is scoped for durable providers.
        // Keeping them scoped prevents one request from capturing another request's access context.
        services.TryAddScoped<SecretEditor>();
        services.TryAddScoped<CreateSecret>();
        services.TryAddScoped<GetSecret>();
        services.TryAddScoped<ListSecrets>();
        services.TryAddScoped<UpdateSecret>();
        services.TryAddScoped<RotateSecret>();
        services.TryAddScoped<RevokeSecret>();
        services.TryAddScoped<DeleteSecret>();
        services.TryAddScoped<TestSecret>();
        services.TryAddScoped<ISecretManager, SecretManager>();
        if (!services.Any(descriptor => descriptor.ServiceType == typeof(SecretsStartupValidator)))
        {
            services.AddSingleton<SecretsStartupValidator>();
            services.AddShellInitializer<SecretsStartupValidator>(LifecyclePhase.Prepare, 0);
            services.AddSingleton<IHostedService>(provider => provider.GetRequiredService<SecretsStartupValidator>());
        }
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IExpressionDescriptorProvider, SecretExpressionDescriptorProvider>());

        return services;
    }
}
