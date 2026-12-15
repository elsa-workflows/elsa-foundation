using System.Text.Json;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;

namespace Elsa.Activities.Http.Kernel;

internal sealed class HttpPreparedRequestTransport(HttpWorkflowTriggerIndex routes) : IRuntimePreparedRequestTransport
{
    public bool HasServedRoute(string method, string path) => routes.Match(method, path) is not null;

    public IReadOnlyList<RuntimePreparedRequestWait>? ReadWaits(RuntimeStandaloneIngressSource source, bool requireCurrentRoute)
    {
        if (HttpPreparedWaitPlan.Read(source) is not { } plan) return null;
        if (requireCurrentRoute && routes.Match(plan.Method, plan.Path) is { Route: var route } &&
            (route.StartsRun || route.Template.Segments.Any(segment => segment.Kind != HttpRouteSegmentKind.Literal) &&
                route.Template.Text != plan.Template))
            return null;
        return plan.Deliveries;
    }

    public RuntimeStandaloneHttpResponse ReadResponse(string actor, JsonElement payload)
    {
        if (HttpWorkflowResponse.Read(payload) is not { StatusCode: <= 599 } instruction)
            throw new InvalidDataException("The retained workflow response instruction is invalid.");
        return new(RuntimeStandaloneHttpResponseState.Ready, actor, instruction.StatusCode, instruction.ContentType, instruction.Body,
            instruction.Headers.ToDictionary(field => field.Key, field => string.Join(", ", field.Value), StringComparer.OrdinalIgnoreCase));
    }
}
