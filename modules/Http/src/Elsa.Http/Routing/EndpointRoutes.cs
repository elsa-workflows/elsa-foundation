using CShells;
using Elsa.Api.AspNetCore;
using Elsa.Http.Core.Routing;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;
using System.Globalization;
using System.Reflection;
using System.Text;

namespace Elsa.Http.Routing;

/// <summary>Reads the routes of the ASP.NET endpoints that this shell serves, its own and those of the host.</summary>
internal sealed class EndpointRoutes(IEnumerable<EndpointDataSource> sources, ShellSettings shell)
{
    // CShells keeps this metadata type internal.
    private const string ShellEndpointMetadataName = "ShellEndpointMetadata";

    private readonly string _shellId = shell.Id.ToString();

    public IEnumerable<HttpRoute> Read() => sources
        .SelectMany(source => source.Endpoints)
        .OfType<RouteEndpoint>()
        .Where(BelongsToThisShell)
        .SelectMany(ToRoutes);

    private bool BelongsToThisShell(RouteEndpoint endpoint)
    {
        var shellMetadata = endpoint.Metadata.FirstOrDefault(metadata => metadata.GetType().Name == ShellEndpointMetadataName);
        if (shellMetadata is null)
            return true;

        var shellId = shellMetadata.GetType().GetProperty("ShellId", BindingFlags.Instance | BindingFlags.Public)?.GetValue(shellMetadata)?.ToString();
        return string.IsNullOrWhiteSpace(shellId) || StringComparer.Ordinal.Equals(shellId, _shellId);
    }

    private static IEnumerable<HttpRoute> ToRoutes(RouteEndpoint endpoint)
    {
        var template = string.IsNullOrWhiteSpace(endpoint.RoutePattern.RawText)
            ? ReconstructRoute(endpoint.RoutePattern)
            : endpoint.RoutePattern.RawText;
        var owner = endpoint.Metadata.GetMetadata<EndpointOwnershipMetadata>()?.OwnerId ?? "the host";
        var methods = endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods;

        return methods is null or []
            ? [new HttpRoute(template, null, owner)]
            : methods.Select(method => new HttpRoute(template, method, owner));
    }

    private static string ReconstructRoute(RoutePattern pattern) =>
        "/" + string.Join("/", pattern.PathSegments.Select(ReconstructSegment));

    private static string ReconstructSegment(RoutePatternPathSegment segment) =>
        string.Concat(segment.Parts.Select(ReconstructPart));

    private static string ReconstructPart(RoutePatternPart part) =>
        part switch
        {
            RoutePatternLiteralPart literal => EscapeLiteral(literal.Content),
            RoutePatternSeparatorPart separator => EscapeLiteral(separator.Content),
            RoutePatternParameterPart parameter => ReconstructParameter(parameter),
            _ => throw new InvalidOperationException($"Unsupported route-pattern part '{part.GetType().FullName}'.")
        };

    private static string ReconstructParameter(RoutePatternParameterPart parameter)
    {
        var builder = new StringBuilder();
        builder.Append('{');
        if (parameter.IsCatchAll)
            builder.Append(parameter.EncodeSlashes ? '*' : "**");
        builder.Append(parameter.Name);

        foreach (var policy in parameter.ParameterPolicies)
        {
            if (string.IsNullOrWhiteSpace(policy.Content))
                throw new InvalidOperationException($"Route parameter '{parameter.Name}' uses an object policy that has no reconstructable inline text.");

            builder.Append(':').Append(policy.Content);
        }

        if (parameter.Default is not null)
            builder.Append('=').Append(Convert.ToString(parameter.Default, CultureInfo.InvariantCulture));
        if (parameter.IsOptional)
            builder.Append('?');
        return builder.Append('}').ToString();
    }

    private static string EscapeLiteral(string value) => value.Replace("{", "{{", StringComparison.Ordinal).Replace("}", "}}", StringComparison.Ordinal);
}
