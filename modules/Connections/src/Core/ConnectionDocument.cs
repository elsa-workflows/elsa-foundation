namespace Elsa.Connections.Core;

public sealed class ConnectionDocument
{
    public ConnectionDefinition Definition { get; set; } = new();
    public ConnectionState State { get; set; } = new();

    public ConnectionRevision GetRevision() => new(Definition.IncarnationId, State.Version);

    /// <summary>Returns a snapshot with independent settings, secret fields, tags and state.</summary>
    public ConnectionDocument Copy()
    {
        var copy = (ConnectionDocument)MemberwiseClone();
        copy.Definition = Definition.Copy();
        copy.State = State.Copy();
        return copy;
    }
}

/// <summary>Identifies one version of a connection, even if its name is reused.</summary>
public readonly record struct ConnectionRevision(string IncarnationId, int Version);
