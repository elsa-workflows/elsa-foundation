using System.Text.Json;
using Elsa.Activities.Http.Receiving;
using Elsa.Workflows.Runtime.Core.StandaloneTriggers;

namespace Elsa.Activities.Http.Routing;

internal sealed record HttpWorkflowRoute(
    ServedTrigger Trigger, IReadOnlyList<string> Methods, HttpRouteTemplate Template, bool StartsRun, HttpEndpointStimulusOptions Options);

internal sealed record HttpWorkflowMatch(HttpWorkflowRoute Route, string Method, IReadOnlyDictionary<string, string> Values);

/// <summary>Validates authored HTTP claims and keeps the router's ordered view of served slots.</summary>
internal sealed class HttpWorkflowTriggerIndex(RuntimeTriggerCapabilities capabilities, HttpEndpointAuthorization authorization) : ITriggerIndex
{
    private readonly object _gate = new();
    private Snapshot _snapshot = new(-1, []);
    private sealed record Snapshot(long Generation, IReadOnlyList<HttpWorkflowRoute> Routes);

    public string KeyPrefix => HttpWorkflowKeys.Namespace;
    public IReadOnlySet<string> ActivityTypes { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        HttpEndpoint.ActivityType
    };

    public TriggerCheck Check(IReadOnlyList<ServedTrigger> candidates, IReadOnlyList<ServedTrigger> served)
    {
        var starts = new Dictionary<string, TriggerStart>(StringComparer.Ordinal);
        try
        {
            var routes = served.Select(Describe).ToList();
            foreach (var trigger in candidates)
            {
                var route = Describe(trigger);
                var conflicting = routes.FirstOrDefault(other => Conflicts(other, route));
                if (conflicting is not null)
                    return new(starts, [new("http.route.conflict", ConflictMessage(conflicting, route))]);
                routes.Add(route);
                if (route.StartsRun)
                    starts.Add(trigger.ActivityId, new(HttpWorkflowKeys.Start(route.Methods, route.Template.Text), TriggerReach.Request)
                    {
                        Addresses = HttpEndpointStimulus.Describe("/" + route.Template.Text, route.Methods)
                            .Select(address => new TriggerAddress(address.StimulusType, address.StimulusHash, address.Metadata)).ToArray()
                    });
            }
        }
        catch (InvalidRoute invalid)
        {
            return new(starts, [Refusal(invalid.Trigger, invalid.Code, invalid.Message)]);
        }
        return new(starts, []);
    }

    public async ValueTask<ActivityFault?> AdmitAsync(IReadOnlyList<ServedTrigger> candidates, CancellationToken cancellationToken = default)
    {
        foreach (var trigger in candidates)
            if (Describe(trigger).Options.Protection is { } protection && await authorization.FindProblemAsync(protection) is { } problem)
                return Refusal(trigger, problem.Code, problem.Message);
        return null;
    }

    public ValueTask ApplyAsync(IReadOnlyList<ServedTrigger> triggers, long generation, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            if (_snapshot.Generation >= generation) return ValueTask.CompletedTask;
            var routes = triggers.Select(Describe).OrderBy(route => route.Template,
                Comparer<HttpRouteTemplate>.Create(HttpRouteTemplate.Compare)).ToArray();
            if (routes.Any(route => route.StartsRun && (route.Trigger.ServedStart is null ||
                route.Trigger.Start is not { Reach: TriggerReach.Request } start ||
                start.Key != HttpWorkflowKeys.Start(route.Methods, route.Template.Text))))
                throw new InvalidOperationException("The HTTP route snapshot lacks a request start's exact served binding.");
            Volatile.Write(ref _snapshot, new Snapshot(generation, routes));
        }
        return ValueTask.CompletedTask;
    }

    internal HttpWorkflowMatch? Match(string method, string path) => Match(method, path, _ => true);

    /// <summary>The start that would take the request, if no more specific wait did.</summary>
    internal HttpWorkflowMatch? MatchStart(string method, string path) => Match(method, path, route => route.StartsRun);

    internal HttpWorkflowMatch? MatchWait(string method, string path) => Match(method, path, route => !route.StartsRun);

    private HttpWorkflowMatch? Match(string method, string path, Func<HttpWorkflowRoute, bool> selects)
    {
        var segments = path.Trim().Trim('/') is { Length: > 0 } trimmed
            ? trimmed.Split('/').Select(Uri.UnescapeDataString).ToArray()
            : [];
        var verb = method.ToUpperInvariant();
        foreach (var route in Volatile.Read(ref _snapshot).Routes)
            if (selects(route) && route.Methods.Contains(verb) && TryMatch(route.Template, segments, out var values))
                return new(route, verb, values);
        return null;
    }

    internal bool StillServesWait(HttpWorkflowMatch match) => Volatile.Read(ref _snapshot).Routes.Any(current =>
        !current.StartsRun && current.Methods.Contains(match.Method) && current.Template.Text == match.Route.Template.Text &&
        current.Trigger.Workflow == match.Route.Trigger.Workflow && current.Trigger.ActivityId == match.Route.Trigger.ActivityId &&
        SameOptions(current.Options, match.Route.Options));

    private HttpWorkflowRoute Describe(ServedTrigger trigger)
    {
        var start = trigger.StartsRun && Read<bool?>(trigger, nameof(HttpEndpoint.CanStartWorkflow)) == true;
        if (!start && !capabilities.ServedRequestWaits)
            throw new InvalidRoute(trigger, "http.route.wait-unavailable",
                "An HTTP Endpoint that waits for a request doesn't run on this host yet: only one that starts the workflow does. Turn on its start-a-workflow option and put it where the workflow begins, or wait for an event instead.");
        var path = Read<string>(trigger, nameof(HttpEndpoint.Path));
        if (path is null)
            throw new InvalidRoute(trigger, "http.route.missing-path", "An HTTP Endpoint requires a literal Path. Its value is missing.");
        HttpRouteTemplate template;
        try { template = HttpRouteTemplate.Parse(path); }
        catch (HttpRouteTemplateException refused) { throw new InvalidRoute(trigger, "http.route.invalid", refused.Message); }

        var authored = Read<string[]>(trigger, nameof(HttpEndpoint.SupportedMethods));
        if (authored?.Any(method => string.IsNullOrWhiteSpace(method) || !method.Trim().All(char.IsAsciiLetter)) == true)
            throw new InvalidRoute(trigger, "http.route.invalid-method", "An HTTP method is a word such as GET or POST.");
        var methods = HttpWorkflowKeys.Methods(authored);

        if (!start && !template.FullyBound)
            throw new InvalidRoute(trigger, "http.route.invalid-wait", "A waiting endpoint's route must be fully bound.");
        if (!start && template.Segments.Any(segment => segment.Kind == HttpRouteSegmentKind.Parameter) &&
            !trigger.BoundInputs.Contains(nameof(HttpEndpoint.RouteValues)))
            throw new InvalidRoute(trigger, "http.route.missing-route-values", "A waiting route with parameters requires Route values.");

        var mode = ReadResponseMode(trigger);
        if (!start && mode == ResponseMode.Async)
            throw new InvalidRoute(trigger, "http.route.invalid-response-mode",
                "Accept and run in background answers a request that starts a workflow. For a waiting endpoint, select the synchronous response mode.");

        var size = Read<long?>(trigger, nameof(HttpEndpoint.RequestSizeLimit));
        var fileSize = Read<long?>(trigger, nameof(HttpEndpoint.FileSizeLimit));
        if (size < 0 || fileSize < 0)
            throw new InvalidRoute(trigger, "http.route.invalid-size", "HTTP size limits must be zero or more.");
        var timeout = Read<TimeSpan?>(trigger, nameof(HttpEndpoint.RequestTimeout));
        var options = new HttpEndpointStimulusOptions(Read<bool?>(trigger, nameof(HttpEndpoint.Authorize)) == true,
            Read<string>(trigger, nameof(HttpEndpoint.Policy)), timeout > TimeSpan.Zero ? timeout : null, size, mode,
            HttpEndpointUploadLimits.From(fileSize, Read<string[]>(trigger, nameof(HttpEndpoint.AllowedFileExtensions)),
                Read<string[]>(trigger, nameof(HttpEndpoint.BlockedFileExtensions)), Read<string[]>(trigger, nameof(HttpEndpoint.AllowedMimeTypes))));
        return new(trigger, methods, template, start, options);
    }

    private static ActivityFault Refusal(ServedTrigger trigger, string code, string message) =>
        new(code, $"Definition '{trigger.Definition}', endpoint '{trigger.ActivityId}': {message}");

    private static ResponseMode ReadResponseMode(ServedTrigger trigger)
    {
        const string input = nameof(HttpEndpoint.ResponseMode);
        if (!trigger.LiteralInputs.TryGetValue(input, out var value))
            return Read<ResponseMode?>(trigger, input) ?? ResponseMode.Sync;
        if (value.ValueKind == JsonValueKind.Null) return ResponseMode.Sync;
        if (value.ValueKind == JsonValueKind.String && HttpRouteResponseModeConverter.ReadName(value.GetString()) is { } parsed)
            return parsed;
        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number) && Enum.IsDefined((ResponseMode)number))
            return (ResponseMode)number;
        throw new InvalidRoute(trigger, "http.route.invalid-response-mode", "Select a literal Sync or Async response mode.");
    }

    private static T? Read<T>(ServedTrigger trigger, string name)
    {
        if (!trigger.LiteralInputs.TryGetValue(name, out var input))
        {
            if (trigger.BoundInputs.Contains(name))
                throw new InvalidRoute(trigger, "http.route.computed-input", $"{name} must be a literal; its value is computed.");
            return default;
        }
        if (input.ValueKind == JsonValueKind.Null && name == nameof(HttpEndpoint.Path))
            throw new InvalidRoute(trigger, "http.route.null-path", "An HTTP Endpoint requires a literal Path. Its value is null.");
        try { return input.Deserialize<T>(Elsa.Serialization.Core.JsonBaseline.Options); }
        catch (JsonException)
        {
            throw new InvalidRoute(trigger, "http.route.invalid-input", $"{name} is not a valid literal HTTP route setting.");
        }
    }

    private static bool Conflicts(HttpWorkflowRoute first, HttpWorkflowRoute second)
    {
        if (!first.Methods.Intersect(second.Methods).Any()) return false;
        var a = first.Template;
        var b = second.Template;
        if (first.StartsRun || second.StartsRun) return a.Shape == b.Shape;
        return a.Segments.Count == b.Segments.Count &&
            a.Segments.Zip(b.Segments).All(pair => pair.First.Kind != HttpRouteSegmentKind.Literal ||
                pair.Second.Kind != HttpRouteSegmentKind.Literal || pair.First.Text == pair.Second.Text) &&
            (a.Text != b.Text || !SameOptions(first.Options, second.Options));
    }

    private static string ConflictMessage(HttpWorkflowRoute first, HttpWorkflowRoute second)
    {
        var a = first.Trigger;
        var b = second.Trigger;
        var route = $"{string.Join(", ", first.Methods.Intersect(second.Methods))} /{second.Template.Text}";
        if (!first.StartsRun && !second.StartsRun)
            return $"Endpoints '{a.ActivityId}' of definition '{a.Definition}' and '{b.ActivityId}' of definition '{b.Definition}' wait on {route}'s shape with other parameter names, another release rule or other request settings; a request matches the shape once. Make them alike or change one route.";
        if (first.StartsRun != second.StartsRun)
            return $"Endpoint '{a.ActivityId}' of definition '{a.Definition}' and endpoint '{b.ActivityId}' of definition '{b.Definition}' are a start and a wait on {route}'s shape; a request reaches one of them. Change the method or path of one of them.";
        return a.Definition == b.Definition
            ? $"Definition '{a.Definition}' starts on {route} at two endpoints, '{a.ActivityId}' and '{b.ActivityId}'; a route starts one workflow at one endpoint. Change the method or path of one of them."
            : $"Definitions '{a.Definition}' and '{b.Definition}' both start on {route}; a route starts one workflow. Change the method or path of one of them.";
    }

    private static bool SameOptions(HttpEndpointStimulusOptions first, HttpEndpointStimulusOptions second) =>
        first with { Upload = null } == second with { Upload = null } &&
        first.UploadLimits.FileSizeLimit == second.UploadLimits.FileSizeLimit &&
        Same(first.UploadLimits.AllowedFileExtensions, second.UploadLimits.AllowedFileExtensions) &&
        Same(first.UploadLimits.BlockedFileExtensions, second.UploadLimits.BlockedFileExtensions) &&
        Same(first.UploadLimits.AllowedMimeTypes, second.UploadLimits.AllowedMimeTypes);

    private static bool Same(IReadOnlyList<string> first, IReadOnlyList<string> second) =>
        first.ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(second);

    private static bool TryMatch(HttpRouteTemplate template, string[] segments, out IReadOnlyDictionary<string, string> values)
    {
        var matched = new Dictionary<string, string>(StringComparer.Ordinal);
        values = matched;
        var i = 0;
        foreach (var segment in template.Segments)
        {
            switch (segment.Kind)
            {
                case HttpRouteSegmentKind.Literal when i < segments.Length && string.Equals(segments[i], segment.Text, StringComparison.OrdinalIgnoreCase):
                    i++;
                    break;
                case HttpRouteSegmentKind.Parameter when i < segments.Length && IsValue(segments[i]):
                    matched[segment.Text] = segments[i++];
                    break;
                case HttpRouteSegmentKind.Optional when i >= segments.Length:
                    break;
                case HttpRouteSegmentKind.Optional when IsValue(segments[i]):
                    matched[segment.Text] = segments[i++];
                    break;
                case HttpRouteSegmentKind.CatchAll:
                    matched[segment.Text] = string.Join('/', segments[i..]);
                    i = segments.Length;
                    break;
                default:
                    return false;
            }
        }
        return i == segments.Length;
    }

    private static bool IsValue(string segment) => segment.Length > 0 && segment is not ("." or "..");

    private sealed class InvalidRoute(ServedTrigger trigger, string code, string message) : Exception(message)
    {
        internal ServedTrigger Trigger { get; } = trigger;
        internal string Code { get; } = code;
    }
}
