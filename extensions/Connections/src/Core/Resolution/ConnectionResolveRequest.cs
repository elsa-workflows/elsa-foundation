namespace Elsa.Connections.Core.Resolution;

public sealed class ConnectionResolveRequest
{
    public required string TenantId { get; init; }
    public required string Name { get; init; }
    public string? RequiredType { get; init; }
    public string Owner { get; init; } = ConnectionOwners.Tenant;

    /// <summary>
    /// When true, a connection in <see cref="ConnectionStatuses.NeedsAuthorization"/> is returned
    /// so authorization can complete. Callers that need credentials still resolve without this flag
    /// and receive <see cref="ConnectionUnavailableException"/>.
    /// </summary>
    public bool AllowNeedsAuthorization { get; init; }
}
