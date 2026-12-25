using System.Security.Cryptography;
using System.Text;
using Elsa.Activities.Http.Receiving;

namespace Elsa.Activities.Http.Routing;

/// <summary>Builds the opaque request keys shared by HTTP endpoint waits and the HTTP edge.</summary>
internal static class HttpWorkflowKeys
{
    internal const string Namespace = "http";

    private static readonly string[] DefaultMethods = ["GET"];

    /// <summary>The methods an endpoint accepts, in one order and each once; GET when none is authored.</summary>
    internal static IReadOnlyList<string> Methods(IEnumerable<string>? authored) =>
        authored?.Select(method => method.Trim().ToUpperInvariant()).Distinct().Order(StringComparer.Ordinal).ToArray() is { Length: > 0 } methods
            ? methods
            : DefaultMethods;

    /// <summary>The one key of a start: an endpoint with several methods is still a single start.</summary>
    internal static string Start(IReadOnlyList<string> methods, string path) => Literal(string.Join(',', methods), path);

    internal static string Literal(string method, string path, HttpEndpointProtection? protection = null) =>
        Make(method, ':', path.Trim().Trim('/').ToLowerInvariant(), protection);

    internal static string Resolved(string method, string path, HttpEndpointProtection? protection = null) =>
        Make(method, '=', path.Trim().Trim('/'), protection);

    internal static string ForRoute(string method, HttpRouteTemplate template, IReadOnlyDictionary<string, string>? values,
        HttpEndpointProtection? protection = null) =>
        template.Segments.Any(segment => segment.Kind != HttpRouteSegmentKind.Literal)
            ? Resolved(method, template.Resolve(values), protection)
            : Literal(method, template.Text, protection);

    /// <summary>
    /// A protected route has other keys than an open one, so a request that skipped a check never reaches a run that waits
    /// behind it. A path too long for a key becomes <c>{#hash}</c>, which cannot be a path itself.
    /// </summary>
    private static string Make(string method, char separator, string path, HttpEndpointProtection? protection)
    {
        var verb = $"{Namespace}:{method.Trim().ToUpperInvariant()}";
        // Escaping keeps the brackets out of the name of the policy.
        var guard = protection is null ? "" : $"[{Uri.EscapeDataString(protection.Policy ?? "")}]";
        var key = verb + guard + separator + path;
        if (ActivityKeyRegistry.Fits(key)) return key;
        var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(guard + path)));
        return $"{verb}{(protection is null ? "" : "[]")}{separator}{{#{hash}}}";
    }
}
