namespace Elsa.Connections.Core.Types;

public sealed class ConnectionTestResult
{
    public bool Succeeded { get; init; }
    public string Message { get; init; } = "";
}
