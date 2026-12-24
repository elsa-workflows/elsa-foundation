namespace Elsa.Secrets.Core.Management;

public sealed class SecretPickerResponse
{
    public ICollection<SecretMetadata> Items { get; set; } = [];
    public bool CanCreateInline { get; set; }
}
