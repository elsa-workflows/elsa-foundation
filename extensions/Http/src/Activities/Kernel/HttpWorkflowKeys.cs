extern alias ActivityContracts;

using System.Security.Cryptography;
using System.Text;
using ActivityContracts::Elsa.Activities;

namespace Elsa.Activities.Http.Kernel;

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

    internal static string Literal(string method, string path) =>
        Make(method, ':', path.Trim().Trim('/').ToLowerInvariant());

    internal static string Resolved(string method, string path) =>
        Make(method, '=', path.Trim().Trim('/'));

    internal static string ForRoute(string method, HttpRouteTemplate template, IReadOnlyDictionary<string, string>? values) =>
        template.Segments.Any(segment => segment.Kind != HttpRouteSegmentKind.Literal)
            ? Resolved(method, template.Resolve(values))
            : Literal(method, template.Text);

    /// <summary>A path too long for a key becomes <c>{#hash}</c>, which cannot be a path itself.</summary>
    private static string Make(string method, char separator, string path)
    {
        var prefix = $"{Namespace}:{method.Trim().ToUpperInvariant()}{separator}";
        var key = prefix + path;
        return ActivityKeyRegistry.Fits(key)
            ? key
            : prefix + "{#" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(path))) + "}";
    }
}
