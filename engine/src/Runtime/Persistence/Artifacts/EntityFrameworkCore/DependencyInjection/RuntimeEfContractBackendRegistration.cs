using Elsa.Workflows.Runtime.Core.Contracts;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.DependencyInjection;

internal static class RuntimeEfContractBackendRegistration
{
    /// <summary>Requires the shared context that Runtime artifact EF persistence owns.</summary>
    public static void EnsurePublicationContext(IServiceCollection services, string owner)
    {
        var artifacts = RuntimeArtifactStoreBackend.Find(services);
        if (artifacts?.Name != RuntimeArtifactStoreBackend.EntityFramework)
            throw new InvalidOperationException(
                $"{owner} requires the Runtime artifact EF provider. Register Runtime artifacts EF persistence first.");

        artifacts.EnsureOwnsRegisteredContracts(services);
        var contexts = services.Where(descriptor => descriptor.ServiceType == typeof(RuntimeDbContext)).ToArray();
        if (contexts.Length != 1)
            throw new InvalidOperationException(
                $"{owner} requires exactly one shared RuntimeDbContext registration owned by Runtime EF persistence.");
        if (!artifacts.Owns(contexts[0]) && WorkflowTestScopeStoreBackend.Find(services)?.Owns(contexts[0]) != true)
            throw new InvalidOperationException($"{owner} refuses to reuse an unowned RuntimeDbContext registration.");
    }
}
