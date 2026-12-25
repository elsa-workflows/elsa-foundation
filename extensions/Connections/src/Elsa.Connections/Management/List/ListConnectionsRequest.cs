namespace Elsa.Connections.Management.List;

internal sealed record ListConnectionsRequest(string? Search = null, string? TypeName = null, string? AuthScheme = null, int? PageSize = null);
