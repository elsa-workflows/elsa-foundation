using System.Text.Json.Serialization;
using Elsa.Secrets.Core.Stores;
using Elsa.Secrets.Core.Types;

namespace Elsa.Secrets.Core;

public sealed class SecretMetadata
{
    public string Id { get; set; } = "";

    [JsonIgnore]
    public string? OwnerId { get; init; }

    /// <summary>The opaque record revision returned by a single-secret lookup, independent of version expiry.</summary>
    [JsonIgnore]
    public string? Revision { get; init; }

    public string TenantId { get; set; } = "";
    public string Name { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string? Description { get; set; }
    public string TypeName { get; set; } = SecretTypeNames.Text;
    public string StoreName { get; set; } = SecretStoreNames.Encrypted;
    public string? Scope { get; set; }
    public ICollection<string> Tags { get; set; } = [];
    public SecretStatus Status { get; set; } = SecretStatus.Active;
    public int? CurrentVersion { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? UpdatedAt { get; set; }
    public DateTimeOffset? ExpiresAt { get; set; }
}
