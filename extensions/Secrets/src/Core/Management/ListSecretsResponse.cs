using Elsa.Primitives.Persistence;

namespace Elsa.Secrets.Core.Management;

public sealed class ListSecretsResponse
{
    public ICollection<SecretMetadata> Items { get; set; } = [];
    public long TotalCount { get; set; }

    public static ListSecretsResponse FromPage(Page<SecretMetadata> page) => new()
    {
        Items = page.Items,
        TotalCount = page.TotalCount
    };
}
