using System.Collections;
using Elsa.Http.Core.Contracts;
using Elsa.Http.Core.Models;
using Elsa.Http.Services;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Template;
using Microsoft.Extensions.Logging.Abstractions;

namespace Elsa.Activities.Testing;

/// <summary>
/// An <see cref="IRouteMatcher"/> over the real ASP.NET <see cref="TemplateParser"/>/<see cref="TemplateMatcher"/>
/// — a verbatim equivalent of the production <c>Elsa.Http.Services.RouteMatcher</c> (which is internal to
/// Elsa.Http). Matching semantics are therefore identical to production, including the precompiled-matcher
/// overload the route table populates (issue #592 item 6). Shared across the HTTP unit/integration test projects
/// (#592 item 18).
/// </summary>
public sealed class TestRouteMatcher : IRouteMatcher
{
    public RouteValueDictionary? Match(string routeTemplate, string route) => Match(Compile(routeTemplate), route);

    public RouteValueDictionary? Match(HttpRouteData routeData, string route) =>
        Match(routeData.CompiledMatcher as TemplateMatcher ?? Compile(routeData.Route), route);

    private static RouteValueDictionary? Match(TemplateMatcher matcher, string route)
    {
        var values = new RouteValueDictionary();
        return matcher.TryMatch(route, values) ? values : null;
    }

    private static TemplateMatcher Compile(string routeTemplate)
    {
        var template = TemplateParser.Parse(routeTemplate);
        return new TemplateMatcher(template, GetDefaults(template));
    }

    private static RouteValueDictionary GetDefaults(RouteTemplate parsedTemplate)
    {
        var result = new RouteValueDictionary();

        foreach (var parameter in parsedTemplate.Parameters)
            if (parameter.DefaultValue != null)
                result.Add(parameter.Name!, parameter.DefaultValue);

        return result;
    }
}

/// <summary>
/// An <see cref="IRouteTable"/> test double that delegates to the <b>production</b> <see cref="RouteTable"/>. Using the real implementation (rather than a list-backed stand-in that
/// preserved insertion order) means the double cannot offer an ordering or matching guarantee production lacks:
/// specificity ordering and precompiled matchers (issue #592 items 1 + 6) are exercised exactly as at runtime.
/// Register as a singleton in an integration host so every scope (the middleware's request scope, the startup
/// task's scope, the index observer's fresh scope) reads and mutates the same table, exactly like production.
/// Shared across the HTTP test projects (#592 item 18).
/// </summary>
public sealed class FakeRouteTable : IRouteTable, IRouteTableSnapshotProvider
{
    private readonly RouteTable _inner = new(NullLogger<RouteTable>.Instance);

    public FakeRouteTable()
    {
    }

    public FakeRouteTable(params string[] templates) => _inner.Refresh(templates).AsTask().GetAwaiter().GetResult();

    public FakeRouteTable(params HttpRouteData[] routes) => _inner.Refresh(routes).AsTask().GetAwaiter().GetResult();

    public ValueTask Add(string route) => _inner.Add(route);
    public ValueTask Add(HttpRouteData httpRouteData) => _inner.Add(httpRouteData);
    public ValueTask Remove(string route) => _inner.Remove(route);
    public ValueTask AddRange(IEnumerable<string> routes) => _inner.AddRange(routes);
    public ValueTask Refresh(IEnumerable<string> routes) => _inner.Refresh(routes);
    public ValueTask Refresh(IEnumerable<HttpRouteData> routes) => _inner.Refresh(routes);
    public ValueTask RemoveRange(IEnumerable<string> routes) => _inner.RemoveRange(routes);
    public IEnumerator<HttpRouteData> GetEnumerator() => _inner.GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    public HttpRouteTableSnapshotLease AcquireSnapshot() => _inner.AcquireSnapshot();
}
