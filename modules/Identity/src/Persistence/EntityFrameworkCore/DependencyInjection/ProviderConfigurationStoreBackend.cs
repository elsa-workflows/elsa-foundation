using Elsa.Foundation.Identity.Core.Iam;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.Foundation.Identity.Persistence.EntityFrameworkCore.DependencyInjection;

/// <summary>
/// Composition ownership marker for the provider-configuration replacement contracts.
/// The captured descriptors tell the EF stores' own registrations from a host's.
/// </summary>
internal sealed record ProviderConfigurationStoreBackend(
    ServiceDescriptor ProviderConfigurationDescriptor,
    ServiceDescriptor RevisionAwareProviderConfigurationDescriptor)
{
    public void EnsureOwnsRegisteredContracts(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        var providerDescriptors = services
            .Where(descriptor => descriptor.ServiceType == typeof(IProviderConfigurationStore))
            .ToArray();
        var revisionDescriptors = services
            .Where(descriptor => descriptor.ServiceType == typeof(IRevisionAwareProviderConfigurationStore))
            .ToArray();
        if (providerDescriptors.Length != 1 ||
            revisionDescriptors.Length != 1 ||
            !ReferenceEquals(providerDescriptors[0], ProviderConfigurationDescriptor) ||
            !ReferenceEquals(revisionDescriptors[0], RevisionAwareProviderConfigurationDescriptor))
        {
            throw new InvalidOperationException(
                $"Provider-configuration EF backend no longer exclusively owns both replacement contracts. " +
                "Remove conflicting host registrations or select only the intended backend.");
        }
    }
}
