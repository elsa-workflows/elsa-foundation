using System.Text.Json;
using Elsa.Primitives.Models;

namespace Elsa.Activities.Http.Receiving;

/// <summary>The atomic, persistable value returned by <see cref="Activities.HttpEndpoint"/>.</summary>
public sealed record HttpEndpointResult(
    [property: Output(Key = "Request", Path = "request")] HttpRequestModel Request,
    [property: Output(Key = "RouteData", Path = "routeData")] IReadOnlyDictionary<string, string> RouteData,
    [property: Output(Key = "ParsedContent", Path = "parsedContent", IsRequired = false)] JsonElement? ParsedContent,
    [property: Output(Key = "Files", Path = "files", Description = "The uploaded files, in request order; empty when there are none.")] IReadOnlyList<WorkflowFile> Files,
    [property: Output(Key = "File", Path = "file", IsRequired = false, Description = "The first uploaded file, or null.")] WorkflowFile? File);
