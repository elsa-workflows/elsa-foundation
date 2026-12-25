extern alias ActivityContracts;

using System.Text.Json;
using Elsa.Activities.Http.Kernel;
using Elsa.Serialization.Core;
using Contracts = ActivityContracts::Elsa.Activities;

namespace Elsa.Activities.Http.Activities;

public sealed partial class HttpEndpoint : Contracts.IStatefulActivity
{
    int Contracts.IStatefulActivity.StateVersion => 1;

    ValueTask<Contracts.ActivityTransition> Contracts.IStatefulActivity.ExecuteAsync(
        Contracts.ActivityExecutionContext context, JsonElement? start)
    {
        if (CanStartWorkflow && start is { ValueKind: not (JsonValueKind.Null or JsonValueKind.Undefined) })
            return ValueTask.FromResult(CompleteRequest(start));

        try
        {
            var template = HttpRouteTemplate.Parse(Path);
            var resolved = template.Segments.Any(segment => segment.Kind == HttpRouteSegmentKind.Parameter);
            if (resolved) _ = template.Resolve(RouteValues);

            var waits = HttpWorkflowKeys.Methods(SupportedMethods).Select(method =>
                resolved
                    ? Contracts.Wait.On(HttpWorkflowKeys.ForRoute(method, template, RouteValues), template.Text)
                    : Contracts.Wait.On(HttpWorkflowKeys.Literal(method, Path))).ToArray();
            return ValueTask.FromResult(new Contracts.ActivityTransition(Contracts.ActivityTransitionKind.Suspend,
                State: JsonSerializer.SerializeToElement(Path), Waits: waits));
        }
        catch (ArgumentException refused) when (refused is HttpRouteTemplateException or HttpFieldsException)
        {
            return ValueTask.FromResult(FaultRequest("http.route.invalid", refused.Message));
        }
    }

    ValueTask<Contracts.ActivityTransition> Contracts.IStatefulActivity.ResumeAsync(
        Contracts.ActivityExecutionContext context, JsonElement state, JsonElement? payload) =>
        ValueTask.FromResult(CompleteRequest(payload));

    ValueTask<Contracts.ActivityTransition?> Contracts.IStatefulActivity.OnCancelled(
        Contracts.ActivityExecutionContext context, JsonElement state) => ValueTask.FromResult<Contracts.ActivityTransition?>(null);

    JsonElement Contracts.IStatefulActivity.MigrateState(int fromVersion, JsonElement state) =>
        throw new Contracts.ActivityStateVersionException(fromVersion, 1);

    internal static Contracts.ActivityTransition CompleteRequest(JsonElement? payload)
    {
        try
        {
            if (payload?.Deserialize<HttpWorkflowRequest>(JsonBaseline.Options) is { Method.Length: > 0, Path: not null } request)
                return new(Contracts.ActivityTransitionKind.Complete,
                    JsonSerializer.SerializeToElement(request.Result(), JsonBaseline.Options));
        }
        catch (JsonException)
        {
            return FaultRequest("http.request.invalid", "The received request has an invalid shape.");
        }
        catch (HttpFieldsException refused)
        {
            return FaultRequest("http.request.invalid", refused.Message);
        }
        return FaultRequest("http.request.invalid", "The endpoint did not receive an HTTP request.");
    }

    private static Contracts.ActivityTransition FaultRequest(string code, string message) =>
        new(Contracts.ActivityTransitionKind.Fault, Fault: new Contracts.ActivityFault(code, message));
}
