using Elsa.Secrets.Core.Persistence;

namespace Elsa.Secrets.Core.Management.List;

/// <summary>Supplies the complete name restriction for the current reader in the given tenant.</summary>
public interface ISecretNameVisibility
{
    Task<SecretNameFilter> GetFilterAsync(string tenantId, CancellationToken cancellationToken = default);
}
