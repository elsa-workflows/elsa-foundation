using Azure.Core;
using Azure.Identity;
using Elsa.Persistence.Core.PostgreSql;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.Persistence.AzureIdentity;

public static class AzureDatabaseIdentityExtensions
{
    /// <summary>
    /// Signs in to Azure Database for PostgreSQL with a Microsoft Entra token, for every connection string without a password. Call it
    /// on the host's own services, so that the host and all its shells share the connection pools.
    /// </summary>
    /// <param name="credential">
    /// The identity to sign in as, or null for <see cref="DefaultAzureCredential"/>, which finds a workload identity or a managed
    /// identity through the standard Azure environment variables.
    /// </param>
    /// <remarks>
    /// Azure SQL needs no registration: with this package in the host, its connection string selects the identity with
    /// <c>Authentication=Active Directory Workload Identity</c> or <c>Active Directory Managed Identity</c>.
    /// </remarks>
    public static IServiceCollection AddAzureDatabaseIdentity(this IServiceCollection services, TokenCredential? credential = null) =>
        services.AddSingleton<IPostgreSqlDataSources>(new AzurePostgreSqlDataSources(credential ?? new DefaultAzureCredential()));
}
