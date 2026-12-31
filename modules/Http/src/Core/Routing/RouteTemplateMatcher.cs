using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Template;

namespace Elsa.Http.Core.Routing;

/// <summary>Matches request paths against one route template. The template is parsed once.</summary>
public sealed class RouteTemplateMatcher
{
    private readonly TemplateMatcher _matcher;

    public RouteTemplateMatcher(string template)
    {
        var parsed = TemplateParser.Parse("/" + template.Trim('/'));
        var defaults = new RouteValueDictionary();
        foreach (var parameter in parsed.Parameters.Where(parameter => parameter.DefaultValue is not null))
            defaults.Add(parameter.Name!, parameter.DefaultValue);
        _matcher = new TemplateMatcher(parsed, defaults);
    }

    /// <summary>Returns the route values, with names that ignore case, or null when the path does not match.</summary>
    public IReadOnlyDictionary<string, string>? Match(string path)
    {
        var values = new RouteValueDictionary();
        return _matcher.TryMatch("/" + path.TrimStart('/'), values)
            ? values.ToDictionary(value => value.Key, value => value.Value?.ToString() ?? string.Empty, StringComparer.OrdinalIgnoreCase)
            : null;
    }
}
