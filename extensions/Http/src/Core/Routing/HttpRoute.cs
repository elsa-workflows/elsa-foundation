namespace Elsa.Http.Core.Routing;

/// <summary>A route that a workflow serves.</summary>
/// <param name="Template">The route template, relative to the workflow endpoints' base path.</param>
/// <param name="Method">The HTTP method, or null for every method.</param>
/// <param name="Owner">Names who reserved the route, for the message about a conflict.</param>
public sealed record HttpRoute(string Template, string? Method, string Owner);
