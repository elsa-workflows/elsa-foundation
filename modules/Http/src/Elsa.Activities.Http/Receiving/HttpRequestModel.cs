using System.Collections.ObjectModel;
using System.Text.Json.Serialization;

namespace Elsa.Activities.Http.Receiving;

/// <summary>The inbound HTTP request as an <see cref="HttpEndpoint"/> shows it to the workflow.</summary>
/// <remarks>
/// The parsed body is not here: the endpoint's <c>ParsedContent</c> output holds it. A standalone trigger also stores this
/// model with the requests it captures.
/// </remarks>
public sealed class HttpRequestModel
{
    /// <summary>Creates a request model from the mutable collection shape exposed by ASP.NET Core.</summary>
    public HttpRequestModel(
        string Path,
        string Method,
        IDictionary<string, string[]> Headers,
        IDictionary<string, string[]> Query,
        string? Body,
        IDictionary<string, string>? RouteData = null,
        IDictionary<string, string[]>? Form = null)
        : this(
            Path,
            Method,
            Headers.ToDictionary(item => item.Key, item => (IReadOnlyList<string>)item.Value, StringComparer.OrdinalIgnoreCase),
            Query.ToDictionary(item => item.Key, item => (IReadOnlyList<string>)item.Value, StringComparer.OrdinalIgnoreCase),
            Body,
            RouteData is null ? null : new Dictionary<string, string>(RouteData, StringComparer.OrdinalIgnoreCase),
            Form?.ToDictionary(item => item.Key, item => (IReadOnlyList<string>)item.Value, StringComparer.Ordinal))
    {
    }

    /// <summary>Creates the persistable wire document and snapshots every collection.</summary>
    [JsonConstructor]
    public HttpRequestModel(
        string Path,
        string Method,
        IReadOnlyDictionary<string, IReadOnlyList<string>>? Headers,
        IReadOnlyDictionary<string, IReadOnlyList<string>>? Query,
        string? Body,
        IReadOnlyDictionary<string, string>? RouteData = null,
        IReadOnlyDictionary<string, IReadOnlyList<string>>? Form = null)
        : this(Path, Method, Headers, Query, Body, RouteData, Form, StringComparer.OrdinalIgnoreCase)
    {
    }

    internal HttpRequestModel(
        string path,
        string method,
        IReadOnlyDictionary<string, IReadOnlyList<string>>? headers,
        IReadOnlyDictionary<string, IReadOnlyList<string>>? query,
        string? body,
        IReadOnlyDictionary<string, string>? routeData,
        IReadOnlyDictionary<string, IReadOnlyList<string>>? form,
        StringComparer queryKeys)
    {
        Path = path;
        Method = method;
        Headers = SnapshotValues(headers);
        Query = SnapshotValues(query, queryKeys);
        Body = body;
        RouteData = Snapshot(routeData);
        // Field names keep their case: a form field is data the author named, unlike a header. It stays
        // off the wire when empty.
        Form = form is { Count: > 0 } ? SnapshotValues(form, StringComparer.Ordinal) : null;
    }

    /// <summary>The endpoint-relative request path (below the configured base path), without leading/trailing slashes.</summary>
    public string Path { get; }

    /// <summary>The HTTP method (verb) of the request.</summary>
    public string Method { get; }

    /// <summary>The request headers, keyed by header name.</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>> Headers { get; }

    /// <summary>The request query-string values, keyed by parameter name.</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>> Query { get; }

    /// <summary>The raw request body as a string, if any. A multipart request shows its form fields as JSON.</summary>
    public string? Body { get; }

    /// <summary>Route parameters extracted from the matched route template, e.g. <c>{ id = "42" }</c> for <c>orders/{id}</c>; empty when the template has none.</summary>
    public IReadOnlyDictionary<string, string> RouteData { get; }

    /// <summary>The form fields of a <c>multipart/form-data</c> request, keyed by field name (spec 1247); null when there are none.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyDictionary<string, IReadOnlyList<string>>? Form { get; }

    private static IReadOnlyDictionary<string, IReadOnlyList<string>> SnapshotValues(
        IReadOnlyDictionary<string, IReadOnlyList<string>>? source,
        StringComparer? comparer = null)
    {
        var snapshot = (source ?? new Dictionary<string, IReadOnlyList<string>>())
            .ToDictionary(
                item => item.Key,
                item => (IReadOnlyList<string>)Array.AsReadOnly(item.Value?.ToArray() ?? []),
                comparer ?? StringComparer.OrdinalIgnoreCase);
        return new ReadOnlyDictionary<string, IReadOnlyList<string>>(snapshot);
    }

    private static IReadOnlyDictionary<string, string> Snapshot(IReadOnlyDictionary<string, string>? source) =>
        new ReadOnlyDictionary<string, string>(
            new Dictionary<string, string>(source ?? new Dictionary<string, string>(), StringComparer.OrdinalIgnoreCase));
}
