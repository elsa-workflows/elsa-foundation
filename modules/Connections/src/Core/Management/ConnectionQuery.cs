namespace Elsa.Connections.Core.Management;

public sealed class ConnectionQuery
{
    public string? Search { get; set; }
    public string? TypeName { get; set; }
    public string? AuthScheme { get; set; }
    public int PageSize { get; set; } = 50;
}
