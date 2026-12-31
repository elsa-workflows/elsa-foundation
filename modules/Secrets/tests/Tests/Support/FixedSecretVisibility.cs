using Elsa.Secrets.Core.Management.List;
using Elsa.Secrets.Core.Persistence;

namespace Elsa.Secrets.Tests.Support;

internal sealed class FixedSecretVisibility(SecretNameFilter filter) : ISecretNameVisibility
{
    public List<string> Tenants { get; } = [];

    public Task<SecretNameFilter> GetFilterAsync(string tenantId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Tenants.Add(tenantId);
        return Task.FromResult(filter);
    }
}
