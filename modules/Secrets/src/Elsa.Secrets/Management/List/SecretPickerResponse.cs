using Elsa.Secrets.Core;
namespace Elsa.Secrets.Management.List;

internal sealed class SecretPickerResponse
{
    public ICollection<SecretMetadata> Items { get; set; } = [];
    public bool CanCreateInline { get; set; }
}
