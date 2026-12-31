using CShells.Lifecycle;
using Elsa.Expressions.Core.Contracts;
using Elsa.Foundation.Identity.Authorization;
using Elsa.Secrets.Core;
using Elsa.Secrets.Core.Management;
using Elsa.Secrets.Expressions;
using Elsa.Secrets.Management;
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
