using System.Security.Cryptography;
using System.Text;

namespace Elsa.Activities.Http.Kernel;

/// <summary>Builds the opaque request keys shared by HTTP endpoint waits and the HTTP edge.</summary>
internal static class HttpWorkflowKeys
{
    internal const string Namespace = "http";
    internal const int MaxReadableKeyBytes = 512;

    internal static string Literal(string method, string path) =>
        Make(method, ':', path.Trim().Trim('/').ToLowerInvariant());

    internal static string Resolved(string method, string path) =>
        Make(method, '=', path.Trim().Trim('/'));

    internal static string ForRoute(string method, HttpRouteTemplate template, IReadOnlyDictionary<string, string>? values) =>
        template.Segments.Any(segment => segment.Kind != HttpRouteSegmentKind.Literal)
            ? Resolved(method, template.Resolve(values))
            : Literal(method, template.Text);

    private static string Make(string method, char separator, string path)
    {
        var prefix = $"{Namespace}:{method.Trim().ToUpperInvariant()}{separator}";
        var key = prefix + path;
        return Encoding.UTF8.GetByteCount(key) <= MaxReadableKeyBytes
            ? key
            : prefix + "#" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(path)));
    }
}
