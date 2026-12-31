namespace Elsa.Connections.Core;

public sealed class ConnectionMetadata
{
    /// <summary>Opaque creation identity; null means the selected store has no trustworthy identity.</summary>
    public string? IncarnationId { get; set; }
    /// <summary>Observed metadata revision; zero means unknown. This does not pin credential versions.</summary>
    public int Version { get; set; }
    public string TenantId { get; set; } = "";
    public string Name { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string TypeName { get; set; } = "";
    public string AuthScheme { get; set; } = "";
    public IDictionary<string, string> Settings { get; set; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    public IReadOnlyList<string> SecretFieldNames { get; set; } = [];
    public string ManagedBy { get; set; } = ConnectionManagedBy.Studio;
    public string Owner { get; set; } = ConnectionOwners.Tenant;
    public string Status { get; set; } = ConnectionStatuses.Ready;
    public DateTimeOffset? LastTestedAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public ICollection<string> Tags { get; set; } = [];
}
