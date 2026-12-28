using Elsa.Secrets.Core.Scopes;
using Elsa.Secrets.Core.Stores;
using Elsa.Secrets.Core.Types;
namespace Elsa.Secrets.Management.Descriptors;

internal sealed class SecretDescriptorsResponse
{
    public ICollection<SecretTypeDescriptor> Types { get; set; } = [];
    public ICollection<SecretStoreDescriptor> Stores { get; set; } = [];
    public ICollection<SecretScopeDescriptor> Scopes { get; set; } = [];
}
