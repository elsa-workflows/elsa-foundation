extern alias ActivityContracts;

using System.Text.Json;
using ActivityContracts::Elsa.Activities;
using Elsa.Http.Core;

namespace Elsa.Activities.Http.Kernel;

/// <summary>Maps the module's route selection to the workflow request port.</summary>
internal sealed class HttpWorkflowDelivery(IWorkflowEvents events, HttpWorkflowTriggerIndex index)
{
    internal ValueTask<EventReply> RequestAsync(HttpWorkflowMatch match, JsonElement payload,
        DateTimeOffset deadline, CancellationToken cancellationToken)
    {
        var route = match.Route;
        if (!route.StartsRun && !index.StillServesWait(route))
            return ValueTask.FromResult(new EventReply(EventReplyStatus.NoReceiver));
        var key = route.StartsRun ? route.Trigger.Start!.Key : HttpWorkflowKeys.ForRoute(route.Method, route.Template, match.Values);
        return events.RequestAsync(key, payload,
            new RequestOptions(Guid.NewGuid().ToString("N"), deadline, ServedStart: route.Trigger.ServedStart)
            {
                StartWithoutReply = route.StartsRun && route.Options.ResponseMode == ResponseMode.Async,
                AllowMultipleWaiters = !route.StartsRun
            }, cancellationToken);
    }
}
