using Elsa.Http.Core.Routing;
using Microsoft.AspNetCore.Routing.Template;
using Microsoft.Extensions.Options;

namespace Elsa.Http.Routing;

/// <inheritdoc />
internal sealed class RouteTable(EndpointRoutes endpoints, IOptions<HttpRoutePublicationOptions> options) : IRouteTable
{
    private volatile Entry[] _entries = [];

    public IReadOnlyList<HttpRoute> Routes => _entries.Select(entry => entry.Route).ToArray();

    public void Replace(IReadOnlyCollection<HttpRoute> routes)
    {
        RefuseConflicts(routes);
        _entries = routes
            .OrderBy(route => TemplateParser.Parse("/" + route.Template.Trim('/')), RouteTemplateSpecificity.Comparer)
            .Select(route => new Entry(route, new RouteTemplateMatcher(route.Template)))
            .ToArray();
    }

    public HttpRouteMatch? Match(string method, string path)
    {
        foreach (var (route, matcher) in _entries)
            if ((route.Method is null || route.Method.Equals(method, StringComparison.OrdinalIgnoreCase)) && matcher.Match(path) is { } values)
                return new HttpRouteMatch(route, values);

        return null;
    }

    private void RefuseConflicts(IReadOnlyCollection<HttpRoute> routes)
    {
        // Endpoints of the host sit at absolute addresses. Without a base path, workflows have no address to share.
        var basePath = options.Value.BasePath?.Trim().Trim('/');
        var claims = string.IsNullOrEmpty(basePath) ? [] : endpoints.Read().ToList();

        foreach (var route in routes)
        {
            var published = route with { Template = $"/{basePath}/{route.Template.Trim('/')}" };
            var address = RouteTemplateIdentity.Canonicalize(published.Template);
            foreach (var claim in claims)
                if ((claim.Method is null || published.Method is null || claim.Method.Equals(published.Method, StringComparison.OrdinalIgnoreCase)) &&
                    RouteTemplateIdentity.Canonicalize(claim.Template) == address)
                    throw new InvalidOperationException(
                        $"HTTP route '{published.Method ?? "*"} {published.Template}' of {published.Owner} is already served by {claim.Owner} at '{claim.Method ?? "*"} {claim.Template}'.");

            claims.Add(published);
        }
    }

    private sealed record Entry(HttpRoute Route, RouteTemplateMatcher Matcher);
}
