namespace Elsa.Connections.Core;

public sealed class ConnectionDocument
{
    public ConnectionDefinition Definition { get; set; } = new();
    public ConnectionState State { get; set; } = new();
}
