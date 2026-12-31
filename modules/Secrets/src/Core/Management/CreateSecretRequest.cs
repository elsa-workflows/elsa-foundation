using Elsa.Secrets.Core.Stores;
using Elsa.Secrets.Core.Types;
namespace Elsa.Secrets.Core.Management;

public sealed class CreateSecretRequest
{
    public string Name { get; init; } = "";
    [System.Text.Json.Serialization.JsonIgnore]
    public string? OwnerId { get; internal init; }
    /// <summary>A host implementation must persist the approved destination alongside the temporary value.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public PendingSecretWrite? PendingWrite { get; internal init; }
    public string? DisplayName { get; set; }
    public string? Description { get; set; }
    public string TypeName { get; set; } = SecretTypeNames.Text;
    public string StoreName { get; set; } = SecretStoreNames.Encrypted;
    public string? Scope { get; set; }
    public ICollection<string> Tags { get; set; } = [];
    public string? Value { get; set; }
    public string? ConfigurationKey { get; set; }
    public DateTimeOffset? ExpiresAt { get; set; }
    public IDictionary<string, string> Metadata { get; set; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
}
