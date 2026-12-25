using Elsa.Workflows.Runtime.Http.Models;

namespace Elsa.Workflows.Runtime.Http.Contracts;

/// <summary>Reads the HTTP routes the per-shell route table has to serve from their durable source.</summary>
public interface IHttpEndpointRoutesResolver
{
    /// <summary>
    /// Returns the current routes with a fingerprint of the rows they came from. Every node keeps its own route table
    /// and compares fingerprints to notice a change another node made, so the fingerprint must move whenever a route or
    /// its metadata changes.
    /// </summary>
    ValueTask<HttpEndpointRouteSet> ResolveRouteSetAsync(CancellationToken cancellationToken = default);
}
