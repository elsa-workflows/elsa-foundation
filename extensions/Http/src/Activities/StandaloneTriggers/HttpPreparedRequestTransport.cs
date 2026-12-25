using System.Text.Json;
using Elsa.Activities.Http.Responding;
using Elsa.Activities.Http.Routing;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;

namespace Elsa.Activities.Http.StandaloneTriggers;

internal sealed class HttpPreparedRequestTransport(HttpWorkflowTriggerIndex routes) : IRuntimePreparedRequestAdapter
{
    public RuntimePreparedRequestKind Classify(RuntimeStandaloneIngressSource source)
    {
        if (source.SourceFamily != "Http" || !TryObject(source.CanonicalPayload, "trigger", out var trigger) ||
            !trigger.TryGetProperty("typeKey", out var type) || type.ValueKind != JsonValueKind.String || !type.ValueEquals("http"))
            return RuntimePreparedRequestKind.Unrecognized;
        return TryObject(trigger, "configuration", out var configuration)
            ? ClassifyConfiguration(configuration)
            : RuntimePreparedRequestKind.Unsupported;
    }

    internal static RuntimePreparedRequestKind ClassifyConfiguration(JsonElement configuration)
    {
        if (!TryObject(configuration, "http", out var http) || !http.TryGetProperty("mode", out var mode) ||
            mode.ValueKind != JsonValueKind.String)
            return RuntimePreparedRequestKind.Unsupported;
        return mode.GetString() switch
        {
            "AsyncFanOut" => RuntimePreparedRequestKind.FanOut,
            "WorkflowResponse" => RuntimePreparedRequestKind.RetainedResponse,
            _ => RuntimePreparedRequestKind.Unsupported
        };
    }

    public bool QualifiesAcceptedRoute(RuntimeIngressWaitCandidate candidate, bool requireIndependentTarget)
    {
        if (candidate.Input is not { ValueKind: JsonValueKind.Object } request ||
            !request.TryGetProperty("method", out var method) || method.ValueKind != JsonValueKind.String ||
            !request.TryGetProperty("path", out var path) || path.ValueKind != JsonValueKind.String ||
            string.IsNullOrWhiteSpace(method.GetString()) || string.IsNullOrWhiteSpace(path.GetString()))
            return false;
        return !requireIndependentTarget || !HasServedRoute(method.GetString()!, "/" + path.GetString()!.TrimStart('/'));
    }

    public string WaitDeliveryOperationDomain => "elsa.runtime.foundation-http-wait-source.v1";

    public string WaitAuthorityConflictCode => "actor-http-wait-authority-conflict";

    private static bool TryObject(JsonElement parent, string name, out JsonElement child)
    {
        child = default;
        return parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out child) && child.ValueKind == JsonValueKind.Object;
    }

    private bool HasServedRoute(string method, string path) => routes.Match(method, path) is not null;

    public IReadOnlyList<RuntimePreparedRequestWait>? ReadWaits(RuntimeStandaloneIngressSource source, bool requireCurrentRoute)
    {
        if (HttpPreparedWaitPlan.Read(source) is not { } plan) return null;
        if (requireCurrentRoute && routes.Match(plan.Method, plan.Path) is { Route: var route } &&
            (route.StartsRun || route.Template.Segments.Any(segment => segment.Kind != HttpRouteSegmentKind.Literal) &&
                route.Template.Text != plan.Template))
            return null;
        return plan.Deliveries;
    }

    internal RuntimeStandaloneHttpResponse ReadResponse(string actor, JsonElement payload)
    {
        if (HttpWorkflowResponse.Read(payload) is not { StatusCode: <= 599 } instruction)
            throw new InvalidDataException("The retained workflow response instruction is invalid.");
        return new(RuntimeStandaloneHttpResponseState.Ready, actor, instruction.StatusCode, instruction.ContentType, instruction.Body,
            instruction.Headers.ToDictionary(field => field.Key, field => string.Join(", ", field.Value), StringComparer.OrdinalIgnoreCase));
    }
}
