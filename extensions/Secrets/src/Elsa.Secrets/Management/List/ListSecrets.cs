using Elsa.Primitives.Persistence;
using Elsa.Secrets.Core;
using Elsa.Secrets.Core.Persistence;

namespace Elsa.Secrets.Management.List;

internal sealed class ListSecrets(ISecretRepository repository, SecretModelMapper mapper, TimeProvider timeProvider)
{
    public async ValueTask<Page<SecretMetadata>> HandleAsync(string tenantId, SecretQuery query, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tenantId);
        var pageSize = Math.Clamp(query.PageSize ?? 50, 1, 250);
        var page = Math.Max(query.Page ?? 0, 0);
        var skip = (int)Math.Min((long)page * pageSize, int.MaxValue);
        var result = await repository.ListPageAsync(
            tenantId,
            new SecretRepositoryListRequest(
                query.Search,
                query.TypeName,
                query.TypeNames.ToArray(),
                query.StoreName,
                query.StoreNames.ToArray(),
                query.Scope,
                query.Status,
                excludedStatus: SecretStatus.Deleted,
                activeOnly: query.ActiveOnly,
                now: timeProvider.GetUtcNow(),
                skip: skip,
                take: pageSize),
            cancellationToken);
        var items = result.Items.Select(mapper.Map).ToArray();

        return Page.Of<SecretMetadata>(items, result.TotalCount);
    }
}
