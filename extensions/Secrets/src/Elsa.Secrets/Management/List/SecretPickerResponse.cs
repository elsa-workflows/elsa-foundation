using Elsa.Secrets.Core;
namespace Elsa.Secrets.Management.List;

public sealed class SecretPickerResponse
{
    public ICollection<SecretMetadata> Items { get; set; } = [];
    public bool CanCreateInline { get; set; }
}
