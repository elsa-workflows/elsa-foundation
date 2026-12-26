namespace Elsa.Http.Core.Routing;

/// <summary>The HTTP routes that standalone triggers serve in this shell, on this node.</summary>
public interface IRouteTable
{
    IReadOnlyList<HttpRoute> Routes { get; }

    /// <summary>Replaces all routes at once. A request sees either the old or the new routes.</summary>
    /// <exception cref="InvalidOperationException">Two routes, or a route and an endpoint of the host, claim the same address. The table keeps its routes.</exception>
    void Replace(IReadOnlyCollection<HttpRoute> routes);

    /// <summary>Finds the most specific route for a request.</summary>
    /// <param name="method">The HTTP method of the request.</param>
    /// <param name="path">The request path, relative to the workflow endpoints' base path.</param>
    HttpRouteMatch? Match(string method, string path);
}
