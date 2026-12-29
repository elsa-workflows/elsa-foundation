using Elsa.Secrets.Core;
using Elsa.Primitives.Persistence;

namespace Elsa.Secrets.Management.List;

internal sealed class ListSecretsResponse
{
    public ICollection<SecretMetadata> Items { get; set; } = [];
    public long TotalCount { get; set; }

    public static ListSecretsResponse FromPage(Page<SecretMetadata> page) => new()
    {
        Items = page.Items,
        TotalCount = page.TotalCount
    };
}
