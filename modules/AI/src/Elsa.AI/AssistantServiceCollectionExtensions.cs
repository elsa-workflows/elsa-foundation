using CShells.Lifecycle;
using Elsa.AI.Core;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.AI;

public static class AssistantServiceCollectionExtensions
{
    /// <summary>Registers the assistant and ties its startup checks and graceful stop to the shell's lifecycle.</summary>
    public static IServiceCollection AddAssistant(this IServiceCollection services)
    {
        services.AddAssistantCore();
        if (!services.Any(descriptor => descriptor.ServiceType == typeof(AssistantShellLifecycle)))
        {
            services.AddShellInitializer<AssistantShellLifecycle>();
            services.AddShellTerminator<AssistantShellLifecycle>(LifecyclePhase.Default, 0);
        }

        return services;
    }
}
