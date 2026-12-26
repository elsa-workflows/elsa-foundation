namespace Elsa.Connections.Core;

public sealed class ConnectionDefinition
{
    /// <summary>Opaque creation identity retained through saves; an empty value denotes legacy/unknown identity.</summary>
    public string IncarnationId { get; set; } = "";
    public string TenantId { get; set; } = "";
    public string Name { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string TypeName { get; set; } = "";
    public string AuthScheme { get; set; } = "";
    public IDictionary<string, string> Settings { get; set; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    public IDictionary<string, ConnectionSecretField> SecretFields { get; set; } = new Dictionary<string, ConnectionSecretField>(StringComparer.Ordinal);
    public string ManagedBy { get; set; } = ConnectionManagedBy.Studio;
    public string Owner { get; set; } = ConnectionOwners.Tenant;
    public ICollection<string> Tags { get; set; } = [];
}
