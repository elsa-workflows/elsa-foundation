using Elsa.Foundation.Identity.Core.Authorization;
using Elsa.Secrets.Core.Persistence;

namespace Elsa.Secrets.Core.Management.List;

/// <summary>Computes the restriction before the list, picker or Attention reads the store.</summary>
public sealed class SecretInventoryScope(
    IEnumerable<IPermissionResourceHandler> handlers,
    IEnumerable<ISecretNameVisibility> policies)
{
    public const string ReadPermission = "secrets:read";

    private readonly ISecretNameVisibility? _policy = policies.ToArray() switch
    {
        [] => null,
        [var policy] => policy,
        _ => throw new InvalidOperationException("Register only one ISecretNameVisibility policy for Secrets browsing.")
    };

    internal bool CanBrowse => _policy is not null || !handlers.Any(MayRestrictNames);

    /// <summary>Identify restrictive handlers with no query policy during host startup.</summary>
    public IReadOnlyList<Type> GetHandlersMissingPolicy() =>
        _policy is null ? handlers.Where(MayRestrictNames).Select(handler => handler.GetType()).ToArray() : [];

    private static bool MayRestrictNames(IPermissionResourceHandler handler) =>
        handler.MayRestrictIndividualResources(ReadPermission);

    /// <summary>Supply a complete filter after the tenant permission check. A missing policy never grants access.</summary>
    public async Task<SecretNameFilter> GetFilterAsync(string tenantId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_policy is null)
            return CanBrowse ? SecretNameFilter.All : throw new SecretInventoryUnavailableException();

        var names = await _policy.GetFilterAsync(tenantId, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        return names ?? throw new SecretInventoryUnavailableException();
    }
}

public sealed class SecretInventoryUnavailableException() : Exception("The visible set of secrets could not be established.");
