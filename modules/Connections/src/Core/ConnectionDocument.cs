namespace Elsa.Connections.Core;

public sealed class ConnectionDocument
{
    public ConnectionDefinition Definition { get; set; } = new();
    public ConnectionState State { get; set; } = new();

    public ConnectionRevision GetRevision() => new(Definition.IncarnationId, State.Version);
}

/// <summary>Identifies one version of a connection, even if its name is reused.</summary>
public readonly record struct ConnectionRevision(string IncarnationId, int Version);
