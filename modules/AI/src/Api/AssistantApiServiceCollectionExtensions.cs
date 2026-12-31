using Elsa.AI.Api.Authorization;
using Elsa.Foundation.Identity.Extensions;
using Elsa.Api.AspNetCore;
using Elsa.AI.Core.Tools;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using MinimalEndpoints;

namespace Elsa.AI.Api;

public static class AssistantApiServiceCollectionExtensions
{
    public static IServiceCollection AddAssistantApi(this IServiceCollection services)
    {
        services.AddHttpContextAccessor();
        services.Replace(ServiceDescriptor.Scoped<IAssistantToolAuthorizer, HttpAssistantToolAuthorizer>());
        services.AddPermissionContributor<AssistantPermissionContributor>();
        return services;
    }

    /// <summary>Adds what the endpoints need besides the assistant itself.</summary>
    internal static IServiceCollection AddAssistantEndpoints(this IServiceCollection services)
    {
        services.AddElsaEndpoints();
        services.TryAddKeyedSingleton<IEndpointFaultRenderer, AssistantRefusalRenderer>(AssistantApi.OwnerId);
        return services;
    }
}
