namespace Elsa.Workflows.Runtime.Http.Contracts;

/// <summary>
/// The one place that rebuilds the per-shell HTTP <see cref="Elsa.Http.Core.Contracts.IRouteTable"/>. Rebuilds run one
/// at a time, because reading the routes and publishing them is not atomic: a rebuild from an older read could
/// otherwise replace a newer table and drop a route.
/// </summary>
public interface IHttpEndpointRouteTableSynchronizer
{
    /// <summary>Rebuilds the route table from the durable routes. Exceptions reach the caller unchanged.</summary>
    ValueTask RefreshAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Rebuilds the route table only when the durable routes differ from the ones it was last built from, whichever node
    /// changed them, and returns whether it did. Exceptions reach the caller unchanged.
    /// </summary>
    ValueTask<bool> ConvergeAsync(CancellationToken cancellationToken = default);
}
