using Azure.Core;
using Azure.Identity;
using Elsa.Connections.Core.NamedCredentials;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace Elsa.Connections.AzureIdentity;

public static class AzureNamedCredentialsExtensions
{
    /// <summary>
    /// Adds the named-credential kind <c>azure</c>, whose tokens Microsoft Entra ID issues to the identity of the host.
    /// </summary>
    /// <param name="credential">
    /// The identity to sign in as, or null for <see cref="DefaultAzureCredential"/>, which finds a workload identity or a
    /// managed identity through the standard Azure environment variables. It must cache its tokens, because each request asks
    /// for one. The first registration wins, so a host's own identity takes precedence over the shell feature.
    /// </param>
    public static IServiceCollection AddAzureNamedCredentials(this IServiceCollection services, TokenCredential? credential = null)
    {
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IAccessTokenSource, AzureAccessTokenSource>(provider => new(
            credential ?? new DefaultAzureCredential(),
            provider.GetRequiredService<IConfiguration>(),
            provider.GetRequiredService<ILogger<AzureAccessTokenSource>>())));
        return services;
    }
}
