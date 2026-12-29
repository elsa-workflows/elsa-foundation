using System.Text;

namespace Elsa.Http.Core.Routing;

/// <summary>The shape of a route template without its parameter names, to find two routes at one address.</summary>
public static class RouteTemplateIdentity
{
    /// <summary>
    /// Erases parameter names for collision checks and keeps constraints and defaults. <c>{*rest}</c> and <c>{**rest}</c>
    /// have one shape: they match the same requests and differ only in the links that ASP.NET Core makes from them.
    /// </summary>
    public static string Canonicalize(string route)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(route);
        var trimmed = route.Trim().Trim('/');
        var builder = new StringBuilder(trimmed.Length);
        var insideParameter = false;
        var parameterName = true;

        foreach (var character in trimmed)
        {
            if (character == '{')
            {
                insideParameter = true;
                parameterName = true;
                builder.Append(character);
                continue;
            }

            if (character == '}')
            {
                insideParameter = false;
                builder.Append(character);
                continue;
            }

            if (insideParameter && parameterName)
            {
                if (character == '*')
                {
                    if (builder[^1] != '*') builder.Append(character);
                    continue;
                }

                if (character is ':' or '=' or '?')
                {
                    parameterName = false;
                    builder.Append(character);
                }
                // Parameter names are intentionally erased. This makes {id} and {name} equivalent while keeping
                // catch-all/optional/constraint/default syntax in the canonical route.
                continue;
            }

            builder.Append(insideParameter ? character : char.ToLowerInvariant(character));
        }

        return "/" + builder;
    }
}
