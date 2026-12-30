using Elsa.Foundation.Identity.Core.Authorization;
using Elsa.Secrets.Core.Management.List;
using Elsa.Secrets.Core.Persistence;

namespace Elsa.Secrets;

/// <summary>Computes the restriction before the list, picker or Attention reads the store.</summary>
internal sealed class SecretInventoryScope(
    IEnumerable<IPermissionResourceHandler> handlers,
    IEnumerable<ISecretNameVisibility> policies)
{
    private readonly ISecretNameVisibility? _policy = policies.ToArray() switch
    {
        [] => null,
        [var policy] => policy,
        _ => throw new InvalidOperationException("Register only one ISecretNameVisibility policy for Secrets browsing.")
    };

    public IReadOnlyList<Type> GetHandlersMissingPolicy() =>
        _policy is null ? handlers.Where(MayRestrictNames).Select(handler => handler.GetType()).ToArray() : [];

    private static bool MayRestrictNames(IPermissionResourceHandler handler) =>
        handler.MayRestrictIndividualResources(SecretsPermissions.Read);

    // Both inventory queries exclude deleted records, so each selected name can contribute at most one row.
    internal static bool CoversLivePage(SecretNameFilter names, SecretRecordStorePage page) =>
        (names.Exclude || page.TotalCount <= names.NormalizedNames.Count) &&
        page.Items.All(secret => names.Matches(secret.Name));

    // Null means the complete restriction is unavailable. An empty selection is a valid filter.
    public async Task<SecretNameFilter?> GetFilterAsync(string tenantId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_policy is null)
            return handlers.Any(MayRestrictNames) ? null : SecretNameFilter.All;

        var names = await _policy.GetFilterAsync(tenantId, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        return names;
    }
}

internal sealed class SecretInventoryUnavailableException() : Exception("The visible set of secrets could not be established.");
