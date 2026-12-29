using Elsa.AI.Api.Authorization;
using Elsa.Foundation.Identity.Extensions;
using Elsa.AI.Core.Tools;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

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
}
