using System.Collections.ObjectModel;
using System.Text.Json.Serialization;
using Elsa.Primitives.Models;
using Elsa.Serialization.Core;

namespace Elsa.Activities.Http.Receiving;

/// <summary>
/// A description of an inbound HTTP request delivered to an <see cref="Activities.HttpEndpoint"/> trigger. It is
/// the forward-compatible payload the endpoint's request middleware serializes as the start stimulus input.
/// </summary>
/// <remarks>
/// <para>
/// The middleware serializes this full model as the stimulus input, and the router's start path carries it on
/// the dedicated stimulus-input channel — separate from workflow inputs by construction —
/// so a workflow started by an <see cref="Activities.HttpEndpoint"/> trigger observes the live request
/// body/headers/query through its trigger activity's Result. Resumed instances receive the same model as the
/// resume input.
/// </para>
/// </remarks>
/// <param name="Path">The endpoint-relative request path (below the configured base path), without leading/trailing slashes.</param>
/// <param name="Method">The HTTP method (verb) of the request.</param>
/// <param name="Headers">The request headers, keyed by header name.</param>
/// <param name="Query">The request query-string values, keyed by parameter name.</param>
/// <param name="Body">The raw request body as a string, if any.</param>
/// <param name="RouteData">Route parameters extracted from the matched route template, e.g. <c>{ id = "42" }</c> for <c>orders/{id}</c>; empty when the template has none. Optional on the wire (older payloads deserialize with null; consumers coalesce to empty).</param>
/// <param name="Form">The form fields of a <c>multipart/form-data</c> or <c>application/x-www-form-urlencoded</c> request, keyed by field name (spec 1247); null when there are none.</param>
/// <param name="Files">The files of a <c>multipart/form-data</c> request, in request order, each with its bytes inline (spec 1247); null when there are none. A multipart request keeps no raw <see cref="Body"/>, so the bytes are stored once.</param>
/// <remarks>
/// <para>
/// <b>Parsed content is not on the wire.</b> The parsed body is <em>derived</em> at the
/// <see cref="Activities.HttpEndpoint"/> activity from <see cref="Body"/> + the request <c>Content-Type</c> header
/// through the deterministic <c>IHttpRequestBodyParser</c> seam, and surfaced only on the activity's
/// <c>ParsedContent</c> output. It is deliberately NOT persisted here: carrying both the raw body and a
/// re-encoded copy of it doubled the durable stimulus payload per run. The parser is deterministic, so the
/// derived value is identical to what the middleware would have persisted.
/// </para>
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
        IDictionary<string, string[]>? Form = null,
        IReadOnlyList<WorkflowFile>? Files = null)
        : this(
            Path,
            Method,
            Headers.ToDictionary(item => item.Key, item => (IReadOnlyList<string>)item.Value, StringComparer.OrdinalIgnoreCase),
            Query.ToDictionary(item => item.Key, item => (IReadOnlyList<string>)item.Value, StringComparer.OrdinalIgnoreCase),
            Body,
            RouteData is null ? null : new Dictionary<string, string>(RouteData, StringComparer.OrdinalIgnoreCase),
            Form?.ToDictionary(item => item.Key, item => (IReadOnlyList<string>)item.Value, StringComparer.Ordinal),
            Files)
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
        IReadOnlyDictionary<string, IReadOnlyList<string>>? Form = null,
        IReadOnlyList<WorkflowFile>? Files = null)
        : this(Path, Method, Headers, Query, Body, RouteData, Form, Files, StringComparer.OrdinalIgnoreCase)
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
        IReadOnlyList<WorkflowFile>? files,
        StringComparer queryKeys)
    {
        Path = path;
        Method = method;
        Headers = SnapshotValues(headers);
        Query = SnapshotValues(query, queryKeys);
        Body = body;
        RouteData = Snapshot(routeData);
        // Field names keep their case: a form field is data the author named, unlike a header. Both stay off the wire
        // when empty, so a request without form content serializes exactly as before.
        Form = form is { Count: > 0 } ? SnapshotValues(form, StringComparer.Ordinal) : null;
        Files = files is { Count: > 0 } ? Array.AsReadOnly(files.ToArray()) : null;
    }

    public string Path { get; }
    public string Method { get; }
    public IReadOnlyDictionary<string, IReadOnlyList<string>> Headers { get; }
    public IReadOnlyDictionary<string, IReadOnlyList<string>> Query { get; }
    public string? Body { get; }
    public IReadOnlyDictionary<string, string> RouteData { get; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyDictionary<string, IReadOnlyList<string>>? Form { get; }

    /// <summary>
    /// The uploaded files on the way to the endpoint. The endpoint gives them as its <c>Files</c> result and leaves them
    /// off its <c>Request</c>, so their bytes are stored once; an author is therefore not offered this member (#6954).
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonShapeIgnore]
    public IReadOnlyList<WorkflowFile>? Files { get; }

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
