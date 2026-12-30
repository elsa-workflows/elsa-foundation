using Elsa.Primitives.Persistence;
using Elsa.Secrets.Core;
using Elsa.Secrets.Core.Persistence;

namespace Elsa.Secrets.Management.List;

internal sealed class ListSecrets(ISecretRecordStore recordStore, SecretInventoryScope inventory, TimeProvider timeProvider)
{
    public async ValueTask<Page<SecretMetadata>> HandleAsync(string tenantId, SecretQuery query, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tenantId);
        var pageSize = Math.Clamp(query.PageSize ?? 50, 1, 250);
        var page = Math.Max(query.Page ?? 0, 0);
        var skip = (int)Math.Min((long)page * pageSize, int.MaxValue);
        var names = await inventory.GetFilterAsync(tenantId, cancellationToken)
            ?? throw new SecretInventoryUnavailableException();
        var now = timeProvider.GetUtcNow();
        var result = await recordStore.ListPageAsync(
            tenantId,
            new SecretRecordStoreListRequest(
                query.Search,
                query.TypeName,
                query.TypeNames,
                query.StoreName,
                query.StoreNames,
                query.Scope,
                query.Status,
                excludedStatus: SecretStatus.Deleted,
                activeOnly: query.ActiveOnly,
                now: now,
                skip: skip,
                take: pageSize,
                names: names),
            cancellationToken);
        if (!SecretInventoryScope.CoversLivePage(names, result) ||
            result.Items.Any(secret => !string.Equals(secret.TenantId, tenantId, StringComparison.Ordinal)))
            throw new SecretInventoryUnavailableException();

        var items = result.Items.Select(secret => secret.ToMetadata(now)).ToArray();

        return Page.Of<SecretMetadata>(items, result.TotalCount);
    }
}
