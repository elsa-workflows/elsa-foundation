namespace Elsa.Http.Core.Routing;

/// <summary>The route that serves a request, with the values its template took from the path.</summary>
public sealed record HttpRouteMatch(HttpRoute Route, IReadOnlyDictionary<string, string> RouteValues);
