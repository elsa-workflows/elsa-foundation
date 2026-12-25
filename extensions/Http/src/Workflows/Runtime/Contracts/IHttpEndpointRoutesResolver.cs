using Elsa.Http.Core.Routing;

namespace Elsa.Workflows.Runtime.Http.Contracts;

/// <summary>Reads the HTTP routes the shell has to serve from their durable source.</summary>
public interface IHttpEndpointRoutesResolver
{
    /// <summary>Returns the current routes, in the same order as long as they do not change.</summary>
    ValueTask<IReadOnlyList<HttpRoute>> ResolveAsync(CancellationToken cancellationToken = default);
}
