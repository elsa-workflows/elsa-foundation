extern alias ActivityContracts;

using System.Text.Json;
using System.Text.Json.Serialization;
using Elsa.Activities.Http.Models;
using Elsa.Activities.Http.Serialization;
using Elsa.Primitives.Models;
using Elsa.Activities.Runtime.Core;
using Elsa.Activities.Runtime.Core.Attributes;
using Elsa.Activities.Runtime.Core.Models;
using Elsa.Http.Core;
using Elsa.Http.Core.Contracts;

namespace Elsa.Activities.Http.Activities;

/// <summary>
/// Receives an HTTP start trigger or suspends with typed HTTP trigger registrations for a mid-flow request.
/// Workflow data is hydrated into plain properties and each attempt returns one closed transition.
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
[Activity("Elsa.HttpEndpoint", Icon = "Webhook")]
[TriggerActivity]
[Version("1.3.0")]
public sealed partial class HttpEndpoint :
    StatefulTriggerActivity<HttpEndpointResult, HttpEndpointState, HttpRequestModel>
{
    public const string ActivityType = "Elsa.HttpEndpoint";
    public const string ResumeTargetId = "resume-target:http-endpoint";
    private const string NonRoutingMethodPlaceholder = "*";
    private static readonly string[] DefaultMethods = ["GET"];
    private readonly IHttpRequestBodyParser _bodyParser;

    public HttpEndpoint(IHttpRequestBodyParser bodyParser)
    {
        _bodyParser = bodyParser;
    }

    /// <summary>The endpoint-relative route template.</summary>
    [ActivityContracts::Elsa.Activities.ActivityInput(Key = nameof(Path))]
    [ActivityInput(Key = nameof(Path), Category = "Simple", Order = 10, Tier = InputTier.Essential)]
    [Required]
    public string Path { get; set; } = string.Empty;

    /// <summary>Values from the running workflow that resolve the parameters of a mid-flow route on the Actor Foundation runtime.</summary>
    [ActivityContracts::Elsa.Activities.ActivityInput(Key = nameof(RouteValues))]
    [ActivityInput(Key = nameof(RouteValues), DisplayName = "Route values",
        Description = "Set the parameters of a mid-flow route from workflow data. Requires the Actor Foundation workflow runtime.",
        Category = "Advanced", Order = 90, Tier = InputTier.Optional)]
    public IReadOnlyDictionary<string, string>? RouteValues { get; set; }

    /// <summary>The accepted HTTP methods; defaults to GET.</summary>
    [ActivityContracts::Elsa.Activities.ActivityInput(Key = nameof(SupportedMethods))]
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
    [ActivityContracts::Elsa.Activities.ActivityInput(Key = nameof(CanStartWorkflow))]
    [ActivityInput(Key = nameof(CanStartWorkflow), DisplayName = "Start new workflows", Description = "Allow incoming requests to start new workflow instances. When off, this activity can still wait for requests in an existing workflow.", Category = "Simple", Order = 0, DefaultValue = "false", DefaultSyntax = "Literal", Tier = InputTier.Setting)]
    [JsonConverter(typeof(HttpRouteSwitchConverter))]
    public bool CanStartWorkflow { get; set; }

    [ActivityContracts::Elsa.Activities.ActivityInput(Key = nameof(Authorize))]
    [ActivityInput(Key = nameof(Authorize), Category = "Advanced", Order = 100, Tier = InputTier.Setting)]
    [JsonConverter(typeof(HttpRouteSwitchConverter))]
    public bool Authorize { get; set; }

    [ActivityContracts::Elsa.Activities.ActivityInput(Key = nameof(Policy))]
    [ActivityInput(Key = nameof(Policy), Category = "Advanced", Order = 110, Tier = InputTier.Setting)]
    public string? Policy { get; set; }

    [ActivityContracts::Elsa.Activities.ActivityInput(Key = nameof(RequestTimeout))]
    [ActivityInput(Key = nameof(RequestTimeout), Category = "Advanced", Order = 120, Tier = InputTier.Optional)]
    public TimeSpan? RequestTimeout { get; set; }

    [ActivityContracts::Elsa.Activities.ActivityInput(Key = nameof(RequestSizeLimit))]
    [ActivityInput(Key = nameof(RequestSizeLimit), Category = "Advanced", Order = 130, Tier = InputTier.Optional)]
    public long? RequestSizeLimit { get; set; }

    /// <summary>The largest uploaded file allowed, in bytes; checked before the workflow sees the request (spec 1247).</summary>
    [ActivityContracts::Elsa.Activities.ActivityInput(Key = nameof(FileSizeLimit))]
    [ActivityInput(Key = nameof(FileSizeLimit), DisplayName = "File size limit", Description = "The maximum size in bytes of each uploaded file. Larger uploads are refused with 413.", Category = "Upload", Order = 140, Tier = InputTier.Optional)]
    public long? FileSizeLimit { get; set; }

    /// <summary>Only uploads with these extensions are allowed; empty allows every extension.</summary>
    [ActivityContracts::Elsa.Activities.ActivityInput(Key = nameof(AllowedFileExtensions))]
    [ActivityInput(Key = nameof(AllowedFileExtensions), DisplayName = "Allowed file extensions", Description = "Only files with these extensions (for example .pdf) are accepted. Leave empty to allow all. Others are refused with 415.", Category = "Upload", Order = 150, Tier = InputTier.Optional)]
    public ICollection<string>? AllowedFileExtensions { get; set; }

    /// <summary>Uploads with these extensions are refused; empty refuses none.</summary>
    [ActivityContracts::Elsa.Activities.ActivityInput(Key = nameof(BlockedFileExtensions))]
    [ActivityInput(Key = nameof(BlockedFileExtensions), DisplayName = "Blocked file extensions", Description = "Files with these extensions (for example .exe) are refused with 415. Leave empty to block none.", Category = "Upload", Order = 160, Tier = InputTier.Optional)]
    public ICollection<string>? BlockedFileExtensions { get; set; }

    /// <summary>Only uploads with these content types are allowed; empty allows every type.</summary>
    [ActivityContracts::Elsa.Activities.ActivityInput(Key = nameof(AllowedMimeTypes))]
    [ActivityInput(Key = nameof(AllowedMimeTypes), DisplayName = "Allowed MIME types", Description = "Only files with these content types (for example application/pdf) are accepted. Leave empty to allow all. Others are refused with 415.", Category = "Upload", Order = 170, Tier = InputTier.Optional)]
    public ICollection<string>? AllowedMimeTypes { get; set; }

    [ActivityContracts::Elsa.Activities.ActivityInput(Key = nameof(ResponseMode))]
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

    protected override ValueTask<ActivityTransition<HttpEndpointResult, HttpEndpointState>> ExecuteAsync(
        ActivityStartContext<HttpRequestModel> context)
    {
        if (ShouldComplete(context))
        {
            var request = context.TryGetTrigger(out var trigger)
                ? NormalizeRequest(trigger) ?? BuildAuthoredRouteModel(Path)
                : BuildAuthoredRouteModel(Path);
            return ValueTask.FromResult(Complete(BuildResult(request)));
        }

        if (RouteValues is not null)
            return ValueTask.FromResult(Fault(new ActivityFault("http.route-values.unsupported",
                "A mid-flow HTTP Endpoint with Route values requires the Actor Foundation workflow runtime.")));

        var registrations = HttpEndpointStimulus
            .Describe(Path, EffectiveMethods(), ReadOptions())
            .Select(descriptor => new ActivityTriggerRegistration<HttpRequestModel>(
                ResumeTargetId,
                descriptor.StimulusType,
                descriptor.StimulusHash,
                metadata: descriptor.Metadata))
            .ToArray();
        return ValueTask.FromResult(Suspend(new HttpEndpointState(Path), registrations));
    }

    [ResumeTarget(ResumeTargetId)]
    protected override ValueTask<ActivityTransition<HttpEndpointResult, HttpEndpointState>> ResumeAsync(
        ActivityResumeContext<HttpEndpointState, HttpRequestModel> context)
    {
        var request = NormalizeRequest(context.Trigger) ?? BuildAuthoredRouteModel(context.State.Path);
        return ValueTask.FromResult(Complete(BuildResult(request)));
    }

    private bool ShouldComplete(ActivityStartContext<HttpRequestModel> context)
    {
        if (!context.IsDirectInvocation)
            return context.IsTriggerDelivery;

        return CanStartWorkflow;
    }

    private HttpEndpointResult BuildResult(HttpRequestModel request)
    {
        var files = request.Files ?? [];
        // The files are their own output, so the Request output does not hold their bytes a second time.
        var withoutFiles = request.Files is null
            ? request
            : new HttpRequestModel(request.Path, request.Method, request.Headers, request.Query, request.Body, request.RouteData, request.Form);
        return new HttpEndpointResult(withoutFiles, request.RouteData, DeriveParsedContent(request), files, files.Count > 0 ? files[0] : null);
    }

    private JsonElement? DeriveParsedContent(HttpRequestModel request)
    {
        // Form content: the fields, a single value as a string and several as an array, as Elsa 3 did (spec 1247 D5).
        if (request.Form is { } form)
            return FormFields(form);
        if (IsFormContent(GetContentType(request.Headers)))
            return FormFields(new Dictionary<string, IReadOnlyList<string>>());

        if (string.IsNullOrEmpty(request.Body))
            return null;

        return _bodyParser.Parse(GetContentType(request.Headers), request.Body);
    }

    private static JsonElement FormFields(IReadOnlyDictionary<string, IReadOnlyList<string>> form)
    {
        var fields = new Dictionary<string, object>(StringComparer.Ordinal);
        foreach (var (name, values) in form)
            fields[name] = values.Count == 1 ? values[0] : values.ToArray();
        return JsonSerializer.SerializeToElement(fields, Elsa.Serialization.Core.JsonBaseline.Options);
    }

    private static bool IsFormContent(string? contentType)
    {
        var mediaType = contentType?.Split(';')[0].Trim();
        return string.Equals(mediaType, "multipart/form-data", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(mediaType, "application/x-www-form-urlencoded", StringComparison.OrdinalIgnoreCase);
    }

    private string[] EffectiveMethods() =>
        SupportedMethods is { Count: > 0 } authored ? authored.ToArray() : DefaultMethods;

    private HttpEndpointStimulusOptions ReadOptions() =>
        new(Authorize, Policy, RequestTimeout, RequestSizeLimit, ResponseMode,
            HttpEndpointUploadLimits.From(FileSizeLimit, AllowedFileExtensions, BlockedFileExtensions, AllowedMimeTypes) is { IsNone: false } upload
                ? upload
                : null);

    private static HttpRequestModel? NormalizeRequest(HttpRequestModel? request)
    {
        if (request is not { Path: not null, Method: not null })
            return null;

        return request;
    }

    private static string? GetContentType(IReadOnlyDictionary<string, IReadOnlyList<string>> headers)
    {
        if (headers is null)
            return null;

        foreach (var (key, values) in headers)
        {
            if (string.Equals(key, "Content-Type", StringComparison.OrdinalIgnoreCase))
                return values is { Count: > 0 } ? values[0] : null;
        }

        return null;
    }

    private static HttpRequestModel BuildAuthoredRouteModel(string path) =>
        new(
            HttpEndpointStimulus.NormalizeTemplate(path),
            NonRoutingMethodPlaceholder,
            new Dictionary<string, string[]>(),
            new Dictionary<string, string[]>(),
            Body: null,
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase));
}
