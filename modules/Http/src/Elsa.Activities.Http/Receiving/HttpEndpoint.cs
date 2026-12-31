using System.Text.Json;
using System.Text.Json.Serialization;
using Elsa.Activities.Http.Headers;
using Elsa.Activities.Http.Routing;
using Elsa.Serialization.Core;

namespace Elsa.Activities.Http.Receiving;

/// <summary>
/// Completes with the request that started the workflow, or waits in a running workflow for a request on its route.
/// </summary>
[RefusesSecretBinding(nameof(Path), SecretBindingRefusalReason.FixedAtPublish)]
[RefusesSecretBinding(nameof(RouteValues), SecretBindingRefusalReason.PersistedByActivity)]
[RefusesSecretBinding(nameof(SupportedMethods), SecretBindingRefusalReason.FixedAtPublish)]
[RefusesSecretBinding(nameof(CanStartWorkflow), SecretBindingRefusalReason.FixedAtPublish)]
[RefusesSecretBinding(nameof(Authorize), SecretBindingRefusalReason.FixedAtPublish)]
[RefusesSecretBinding(nameof(Policy), SecretBindingRefusalReason.FixedAtPublish)]
[RefusesSecretBinding(nameof(RequestTimeout), SecretBindingRefusalReason.FixedAtPublish)]
[RefusesSecretBinding(nameof(RequestSizeLimit), SecretBindingRefusalReason.FixedAtPublish)]
[RefusesSecretBinding(nameof(ResponseMode), SecretBindingRefusalReason.FixedAtPublish)]
[RefusesSecretBinding(nameof(FileSizeLimit), SecretBindingRefusalReason.FixedAtPublish)]
[RefusesSecretBinding(nameof(AllowedFileExtensions), SecretBindingRefusalReason.FixedAtPublish)]
[RefusesSecretBinding(nameof(BlockedFileExtensions), SecretBindingRefusalReason.FixedAtPublish)]
[RefusesSecretBinding(nameof(AllowedMimeTypes), SecretBindingRefusalReason.FixedAtPublish)]
[Activity(ActivityType, Icon = "Webhook")]
[TriggerActivity]
[ActivitySideEffectProfile(SideEffectProfile.ReplaySafe)]
[Version("1.4.1")]
public sealed class HttpEndpoint : StatefulActivity<HttpEndpointResult, string, JsonElement?>
{
    public const string ActivityType = "Elsa.HttpEndpoint";

    /// <summary>The endpoint-relative route template.</summary>
    [ActivityInput(Key = nameof(Path), Category = "Simple", Order = 10, Tier = InputTier.Essential)]
    [Required]
    public string Path { get; set; } = string.Empty;

    /// <summary>Values from the running workflow that resolve the parameters of a mid-flow route.</summary>
    [ActivityInput(Key = nameof(RouteValues), DisplayName = "Route values",
        Description = "Set the parameters of a mid-flow route from workflow data.",
        Category = "Advanced", Order = 90, Tier = InputTier.Optional)]
    public IReadOnlyDictionary<string, string>? RouteValues { get; set; }

    /// <summary>The accepted HTTP methods; defaults to GET.</summary>
    [ActivityInput(
        Key = nameof(SupportedMethods),
        Category = "Simple",
        Order = 20,
        UIHint = ActivityInputUIHints.CheckList,
        Options = ["GET", "POST", "PUT", "HEAD", "DELETE"],
        DefaultValue = "[\"GET\"]",
        DefaultSyntax = "Literal",
        Tier = InputTier.Essential)]
    public ICollection<string>? SupportedMethods { get; set; }

    /// <summary>Whether this node may start a workflow.</summary>
    [ActivityInput(Key = nameof(CanStartWorkflow), DisplayName = "Start new workflows", Description = "Allow incoming requests to start new workflow instances. When off, this activity can still wait for requests in an existing workflow.", Category = "Simple", Order = 0, DefaultValue = "false", DefaultSyntax = "Literal", Tier = InputTier.Setting)]
    [JsonConverter(typeof(HttpRouteSwitchConverter))]
    public bool CanStartWorkflow { get; set; }

    [ActivityInput(Key = nameof(Authorize), Category = "Advanced", Order = 100, Tier = InputTier.Setting)]
    [JsonConverter(typeof(HttpRouteSwitchConverter))]
    public bool Authorize { get; set; }

    [ActivityInput(Key = nameof(Policy), Category = "Advanced", Order = 110, Tier = InputTier.Setting)]
    public string? Policy { get; set; }

    [ActivityInput(Key = nameof(RequestTimeout), Category = "Advanced", Order = 120, Tier = InputTier.Optional)]
    public TimeSpan? RequestTimeout { get; set; }

    [ActivityInput(Key = nameof(RequestSizeLimit), Category = "Advanced", Order = 130, Tier = InputTier.Optional)]
    public long? RequestSizeLimit { get; set; }

    /// <summary>The largest uploaded file allowed, in bytes; checked before the workflow sees the request (spec 1247).</summary>
    [ActivityInput(Key = nameof(FileSizeLimit), DisplayName = "File size limit", Description = "The maximum size in bytes of each uploaded file. Larger uploads are refused with 413.", Category = "Upload", Order = 140, Tier = InputTier.Optional)]
    public long? FileSizeLimit { get; set; }

    /// <summary>Only uploads with these extensions are allowed; empty allows every extension.</summary>
    [ActivityInput(Key = nameof(AllowedFileExtensions), DisplayName = "Allowed file extensions", Description = "Only files with these extensions (for example .pdf) are accepted. Leave empty to allow all. Others are refused with 415.", Category = "Upload", Order = 150, Tier = InputTier.Optional)]
    public ICollection<string>? AllowedFileExtensions { get; set; }

    /// <summary>Uploads with these extensions are refused; empty refuses none.</summary>
    [ActivityInput(Key = nameof(BlockedFileExtensions), DisplayName = "Blocked file extensions", Description = "Files with these extensions (for example .exe) are refused with 415. Leave empty to block none.", Category = "Upload", Order = 160, Tier = InputTier.Optional)]
    public ICollection<string>? BlockedFileExtensions { get; set; }

    /// <summary>Only uploads with these content types are allowed; empty allows every type.</summary>
    [ActivityInput(Key = nameof(AllowedMimeTypes), DisplayName = "Allowed MIME types", Description = "Only files with these content types (for example application/pdf) are accepted. Leave empty to allow all. Others are refused with 415.", Category = "Upload", Order = 170, Tier = InputTier.Optional)]
    public ICollection<string>? AllowedMimeTypes { get; set; }

    [ActivityInput(
        Key = nameof(ResponseMode),
        DisplayName = "Response mode",
        Description = "Choose whether to wait for the workflow response or accept the request and run the workflow in the background.",
        Category = "Simple",
        Order = 30,
        UIHint = ActivityInputUIHints.Dropdown,
        DefaultValue = "Sync",
        Tier = InputTier.Essential)]
    [ActivityInputOption("Wait for workflow response", ResponseMode.Sync)]
    [ActivityInputOption("Accept and run in background", ResponseMode.Async)]
    [JsonConverter(typeof(HttpRouteResponseModeConverter))]
    public ResponseMode ResponseMode { get; set; } = ResponseMode.Sync;

    protected override ValueTask<ActivityTransition> ExecuteAsync(ActivityExecutionContext context, JsonElement? start)
    {
        if (CanStartWorkflow && start is not null)
            return ValueTask.FromResult(CompleteRequest(start));

        try
        {
            var template = HttpRouteTemplate.Parse(Path);
            var resolved = template.Segments.Any(segment => segment.Kind == HttpRouteSegmentKind.Parameter);
            if (resolved) _ = template.Resolve(RouteValues);
            var protection = HttpEndpointProtection.Of(Authorize, Policy);

            return ValueTask.FromResult(Suspend(Path, [.. HttpWorkflowKeys.Methods(SupportedMethods).Select(method => resolved
                ? Wait.On(HttpWorkflowKeys.ForRoute(method, template, RouteValues, protection), template.Text)
                : Wait.On(HttpWorkflowKeys.Literal(method, Path, protection)))]));
        }
        catch (ArgumentException refused) when (refused is HttpRouteTemplateException or HttpFieldsException)
        {
            return ValueTask.FromResult(Fault("http.route.invalid", refused.Message));
        }
    }

    protected override ValueTask<ActivityTransition> ResumeAsync(ActivityExecutionContext context, string state, JsonElement? payload) =>
        ValueTask.FromResult(CompleteRequest(payload));

    internal static ActivityTransition CompleteRequest(JsonElement? payload)
    {
        try
        {
            if (payload?.Deserialize<HttpWorkflowRequest>(JsonBaseline.Options) is { Method.Length: > 0, Path: not null } request)
                return Complete(request.Result());
        }
        catch (JsonException)
        {
            return Fault("http.request.invalid", "The received request has an invalid shape.");
        }
        catch (HttpFieldsException refused)
        {
            return Fault("http.request.invalid", refused.Message);
        }
        return Fault("http.request.invalid", "The endpoint did not receive an HTTP request.");
    }
}
