using Elsa.Secrets.Core;

namespace Elsa.Secrets.Management.List;

internal sealed class SecretPickerResponse
{
    public required ICollection<SecretMetadata> Items { get; init; }
    public required bool HasMore { get; init; }
    public required bool CanCreateInline { get; init; }
}
