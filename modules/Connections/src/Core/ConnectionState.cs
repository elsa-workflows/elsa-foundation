namespace Elsa.Connections.Core;

public sealed class ConnectionState
{
    public string Status { get; set; } = ConnectionStatuses.Ready;
    public string? GrantSecretName { get; set; }
    public int? GrantSecretVersion { get; set; }
    public DateTimeOffset? LastTestedAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? UpdatedAt { get; set; }
    public int Version { get; set; }

    internal ConnectionState Copy() => (ConnectionState)MemberwiseClone();
}
