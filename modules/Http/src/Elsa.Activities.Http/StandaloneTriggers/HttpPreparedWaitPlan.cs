using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa.Activities.Http.Headers;
using Elsa.Activities.Http.Receiving;
using Elsa.Activities.Http.Routing;
using Elsa.Workflows.Runtime.Core.Constants;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;
using System.Text.Json.Serialization;
using System.Security.Cryptography;
using Elsa.Serialization.Core;

namespace Elsa.Activities.Http.StandaloneTriggers;

/// <summary>Reconstructs the detached wait cohort from an accepted standalone HTTP capture.</summary>
internal sealed record HttpPreparedWaitPlan(string Method, string Path, string Template, IReadOnlyList<RuntimePreparedRequestWait> Deliveries)
{
    internal const int MaxKeys = 17;
    internal const int MaxPathLength = 512;

    /// <summary>Whether requests on the route can be admitted. A standalone trigger on another route would refuse them all.</summary>
    internal static bool Supports(HttpRouteTemplate route) => route.Segments.Count > 0 && route.FullyBound &&
        route.Segments.Count(segment => segment.Kind == HttpRouteSegmentKind.Parameter) <= HttpFields.MaxFields &&
        route.Segments.All(segment => segment.Kind == HttpRouteSegmentKind.Parameter || IsSafeSegment(segment.Text));

    internal static HttpPreparedWaitPlan? Read(RuntimeStandaloneIngressSource source)
    {
        if (!source.CanonicalPayload.TryGetProperty("waitCandidate", out var saved) ||
            saved.ValueKind != JsonValueKind.Object ||
            !source.CanonicalPayload.TryGetProperty("submittedIntent", out var intent)) return null;
        try
        {
            if (saved.Deserialize<RuntimeIngressWaitCandidate>(JsonBaseline.Options) is not { Input: { } input } candidate ||
                candidate.Metadata.GetValueOrDefault(RuntimeMetadataKeys.StandaloneHttpExactPath) is not { } path ||
                input.Deserialize<CapturedRequest>(JsonBaseline.Options) is not { Method.Length: > 0, Headers: not null, RouteData: not null } request ||
                !SafeRelativePath(path) ||
                intent.GetProperty("method").GetString() != request.Method ||
                !string.Equals(request.Path, path, StringComparison.OrdinalIgnoreCase) ||
                intent.GetProperty("path").GetString() is not { } publicPath || !publicPath.StartsWith('/') ||
                !publicPath.TrimEnd('/').EndsWith("/" + path, StringComparison.Ordinal) ||
                intent.GetProperty("rawQuery").GetString() is not { } rawQuery ||
                !TryReadBody(intent, request.Body, out var body, out var parsed) ||
                source.CanonicalPayload.GetProperty("trigger").GetProperty("configuration").GetProperty("path").GetString() is not { } route)
                return null;
            var template = HttpRouteTemplate.Parse(route);
            var names = HttpFields.RouteValues(request.RouteData);
            if (!template.FullyBound || !SameConcretePath(template, path, names)) return null;

            var model = new CapturedWaitPayload(request.Method, publicPath, body)
            {
                Headers = HttpFields.RequestHeaders(Flatten(request.Headers)),
                Query = HttpFields.Query(HttpRequestFields.QueryPairs(rawQuery)),
                // The designer's request path and body text (spec 1257), as the captured request holds them.
                EndpointPath = request.Path.Trim('/'),
                BodyText = parsed ? request.Body : null
            };
            if (ResolvedPaths(path) is not { } variants) return null;
            var literal = HttpWorkflowKeys.Literal(request.Method, path);
            var deliveries = new List<RuntimePreparedRequestWait> { new(literal, JsonSerializer.Serialize(model, JsonBaseline.Options)) };
            var matches = template.Segments.Any(segment => segment.Kind == HttpRouteSegmentKind.Parameter)
                ? HttpWorkflowKeys.ForRoute(request.Method, template, names)
                : null;
            var suffix = matches is null ? null : "/http-route/" + Convert.ToHexStringLower(TemplateHash(template.Text));
            var alternate = suffix is null ? null : "/match/" + Convert.ToHexString(TemplateHash(template.Text));
            foreach (var variant in variants)
            {
                var key = HttpWorkflowKeys.Resolved(request.Method, variant);
                // A stamped alternate is the same template for a different case-sensitive parameter value.
                // An unstamped or differently stamped alternate could belong to another template's literal.
                deliveries.Add(new(key, key == matches ? JsonSerializer.Serialize(model with { RouteValues = names }, JsonBaseline.Options) : null, suffix, alternate));
            }
            return new(request.Method, "/" + path, template.Text, deliveries);
        }
        catch (Exception error) when (error is JsonException or HttpRouteTemplateException or HttpFieldsException or InvalidOperationException or KeyNotFoundException)
        {
            return null;
        }
    }

    private static bool TryReadBody(JsonElement intent, string? text, out JsonNode? body, out bool parsed)
    {
        body = null;
        parsed = false;
        if (text is null) return true;
        if (!MediaTypeHeaderValue.TryParse(intent.GetProperty("contentType").GetString(), out var contentType) ||
            contentType.MediaType is not { } mediaType) return false;
        if (mediaType.StartsWith("text/", StringComparison.OrdinalIgnoreCase))
        {
            // The ordinary body model retains UTF-8 text only. Refuse a different declared decoder
            // before accepting an engine source rather than hand the wait replacement characters.
            if (HttpRequestFields.EncodingOf(contentType.CharSet?.Trim('"'))?.CodePage != Encoding.UTF8.CodePage) return false;
            body = JsonValue.Create(text);
            return true;
        }

        if (!HttpRequestFields.IsJson(mediaType)) return false;
        body = JsonNode.Parse(text);
        parsed = true;
        return true;
    }

    private static IReadOnlyList<string>? ResolvedPaths(string path)
    {
        // Historical route literals are lower case while historical parameter values retain case. Inspect
        // every possible resolved key without consulting today's publication. Bound the alias probes distinctly
        // from the payload copies (one literal input and at most one attested resolved input).
        var variants = new List<string> { "" };
        foreach (var segment in path.Split('/'))
        {
            var lower = segment.ToLowerInvariant();
            var count = variants.Count;
            if (segment != lower && 2 * count >= MaxKeys) return null;
            for (var index = 0; index < count; index++)
            {
                var parent = variants[index];
                variants[index] = parent + "/" + segment;
                if (lower != segment) variants.Add(parent + "/" + lower);
            }
        }
        return variants;
    }

    private static bool SameConcretePath(HttpRouteTemplate template, string path, IReadOnlyDictionary<string, string> values)
    {
        var actual = path.Split('/');
        return actual.Length == template.Segments.Count && template.Segments.Zip(actual).All(pair => pair.First.Kind switch
        {
            HttpRouteSegmentKind.Literal => string.Equals(pair.First.Text, pair.Second, StringComparison.OrdinalIgnoreCase),
            HttpRouteSegmentKind.Parameter => values.TryGetValue(pair.First.Text, out var value) && value == pair.Second,
            _ => false
        });
    }

    private static bool SafeRelativePath(string path) => path.Length is > 0 and <= MaxPathLength &&
        path.Split('/').All(IsSafeSegment);

    private static bool IsSafeSegment(string segment) => segment.Length > 0 && segment is not ("." or "..") &&
        segment.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '.' or '_' or '~');

    private static IEnumerable<KeyValuePair<string, string>> Flatten(IReadOnlyDictionary<string, string[]> fields) =>
        fields.SelectMany(field => field.Value.Select(value => KeyValuePair.Create(field.Key, value)));

    private sealed record CapturedRequest(string Method, string Path, string? Body, Dictionary<string, string[]> Headers,
        Dictionary<string, string> RouteData);
    private static byte[] TemplateHash(string template) => SHA256.HashData(Encoding.UTF8.GetBytes(template));

    // The existing prepared delivery digest includes the exact payload string. Preserve its property order,
    // casing and null omissions so an accepted operation still names the same delivery after restart.
    private sealed record CapturedWaitPayload(string Method, string Path, JsonNode? Body)
    {
        public IReadOnlyDictionary<string, string> Query { get; init; } = HttpFields.None;
        public IReadOnlyDictionary<string, string> Headers { get; init; } = HttpFields.None;
        public IReadOnlyDictionary<string, string> RouteValues { get; init; } = HttpFields.None;

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? EndpointPath { get; init; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? BodyText { get; init; }
    }
}
