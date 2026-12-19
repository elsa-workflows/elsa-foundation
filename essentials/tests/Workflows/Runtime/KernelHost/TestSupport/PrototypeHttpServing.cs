using Elsa.Activities;
using Kernel.Native;

namespace Elsa.Workflows.Runtime.KernelHost;

/// <summary>Installs the Native HTTP prototype in standalone conformance fixtures.</summary>
public static class PrototypeHttpServing
{
    public static KernelServing WithPrototypeHttp(this KernelServing serving)
    {
        serving.PrototypeRequestStarts = slots =>
        {
            foreach (var slot in slots.Where(slot => slot.Revision == 0))
            {
                var workflow = slot.Workflow;
                foreach (var node in workflow.Nodes.Values.OrderBy(node => node.Id, StringComparer.Ordinal))
                    if (TestSupport.PrototypeHttpMapping.FindShape(node.Type)?.PrototypeRefusal?.Invoke(serving.Capabilities, workflow, node) is { } reason)
                        throw new InvalidOperationException($"Host workflow '{workflow.Id}', node '{node.Id}': {reason}");
            }
            HttpRoutes routes;
            try { routes = Routes(slots); }
            catch (HttpRouteConflictException error) { throw new ServedTriggerConflictException(error.Message); }
            return slots.ToDictionary(slot => slot.SlotId, slot =>
                (IReadOnlyDictionary<string, TriggerStart>)routes.Routes.Where(route => route.Start && route.Workflow == slot.Workflow.Id)
                    .ToDictionary(route => route.Node, route =>
                        new TriggerStart(HttpRoutes.Key(route.Method, route.Template.Text), TriggerReach.Request), StringComparer.Ordinal),
                StringComparer.Ordinal);
        };
        return serving;
    }

    public static HttpRoutes Routes(this KernelServing serving) => Routes(serving.Slots);

    public static (NativeHttpRouteMatch Route, KernelServedSlot? Slot)? MatchHttp(this KernelServing serving, string method, string path)
    {
        var slots = serving.Slots;
        var match = HttpRouteMatcher.Match(Routes(slots), method, path);
        if (match.Route is not { } route || !route.Start && !serving.Capabilities.RequestWaits) return null;
        return (match, route.Start ? slots.Single(slot => slot.Workflow.Id == route.Workflow) : null);
    }

    internal static (HttpRoute Route, KernelServedSlot Slot)? HttpStart(this KernelServing serving, HttpRoute matched)
    {
        var slots = serving.Slots;
        var route = Routes(slots).Routes.FirstOrDefault(candidate => candidate.Start &&
            candidate.Method == matched.Method && candidate.Template.Text == matched.Template.Text &&
            candidate.Workflow == matched.Workflow && candidate.Node == matched.Node &&
            candidate.RespondBeforeCommit == matched.RespondBeforeCommit && candidate.Options == matched.Options);
        return route is null ? null : (route, slots.Single(slot => slot.Workflow.Id == route.Workflow));
    }

    private static HttpRoutes Routes(IEnumerable<KernelServedSlot> slots)
    {
        var registry = new WorkflowRegistry();
        foreach (var slot in slots.OrderBy(slot => slot.SlotId, StringComparer.Ordinal)) registry.Add(slot.Workflow);
        return new HttpRoutes(registry);
    }
}
