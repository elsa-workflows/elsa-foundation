using System.Text.Json;
using Elsa.Primitives.Models;
using Elsa.Activities.Runtime.Core.Attributes;

namespace Elsa.Activities.Http.Models;

/// <summary>The atomic, persistable value returned by <see cref="Activities.HttpEndpoint"/>.</summary>
public sealed record HttpEndpointResult(
    [property: Output(Key = "Request", Path = "request")] HttpRequestModel Request,
    [property: Output(Key = "RouteData", Path = "routeData")] IReadOnlyDictionary<string, string> RouteData,
    [property: Output(Key = "ParsedContent", Path = "parsedContent", IsRequired = false)] JsonElement? ParsedContent,
    [property: Output(Key = "Files", Path = "files", Description = "The uploaded files, in request order; empty when there are none.")] IReadOnlyList<WorkflowFile> Files,
    [property: Output(Key = "File", Path = "file", IsRequired = false, Description = "The first uploaded file, or null.")] WorkflowFile? File);

/// <summary>The complete private state required to produce a defensive authored-route fallback on resume.</summary>
public sealed record HttpEndpointState(string Path);
